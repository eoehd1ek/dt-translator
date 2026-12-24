package com.eoehd1ek.dt

import com.github.benmanes.caffeine.cache.Caffeine
import com.openai.models.completions.CompletionUsage
import io.micrometer.core.instrument.simple.SimpleMeterRegistry
import org.slf4j.LoggerFactory
import org.springframework.ai.chat.messages.SystemMessage
import org.springframework.ai.chat.messages.UserMessage
import org.springframework.ai.chat.model.ChatModel
import org.springframework.ai.chat.prompt.Prompt
import org.springframework.beans.factory.annotation.Autowired
import org.springframework.http.HttpStatus
import org.springframework.stereotype.Component
import org.springframework.stereotype.Service
import org.springframework.web.server.ResponseStatusException
import tools.jackson.core.JacksonException
import tools.jackson.databind.DeserializationFeature
import tools.jackson.databind.ObjectMapper
import java.text.Normalizer
import java.time.Duration
import java.util.Locale
import java.util.concurrent.CancellationException
import java.util.concurrent.CompletableFuture
import java.util.concurrent.ConcurrentHashMap
import java.util.concurrent.ExecutionException

private val SLASH_COMMAND = Regex("^/[A-Za-z0-9_-]+$")
private val KOREAN_OCR_CORRECTION_TOKENS = listOf("연구실", "리안")

internal fun needsTranslation(text: String): Boolean {
	val trimmed = text.trim()
	if (trimmed.isEmpty() || SLASH_COMMAND.matches(trimmed)) return false
	return trimmed.codePoints().anyMatch(Character::isLetter)
}

internal fun isAlreadyInTargetLanguage(text: String, target: TargetLanguage): Boolean {
	val trimmed = text.trim()
	if (trimmed.isEmpty()) return false
	return when (target) {
		TargetLanguage.KO -> {
			var hasHangul = false
			var index = 0
			while (index < trimmed.length) {
				val cp = trimmed.codePointAt(index)
				index += Character.charCount(cp)
				if (!Character.isLetter(cp)) continue
				if (Character.UnicodeScript.of(cp) != Character.UnicodeScript.HANGUL) return false
				hasHangul = true
			}
			hasHangul && KOREAN_OCR_CORRECTION_TOKENS.none { it in trimmed }
		}
		TargetLanguage.JA -> {
			var hasKana = false
			var index = 0
			while (index < trimmed.length) {
				val cp = trimmed.codePointAt(index)
				index += Character.charCount(cp)
				if (!Character.isLetter(cp)) continue
				when (Character.UnicodeScript.of(cp)) {
					Character.UnicodeScript.HIRAGANA, Character.UnicodeScript.KATAKANA -> hasKana = true
					Character.UnicodeScript.HAN, Character.UnicodeScript.COMMON -> Unit
					else -> return false
				}
			}
			hasKana
		}
		TargetLanguage.EN, TargetLanguage.ZH_CN, TargetLanguage.ZH_TW -> false
	}
}

internal fun normalizeText(text: String): String = buildString {
	Normalizer.normalize(text.trim(), Normalizer.Form.NFKC).lowercase(Locale.ROOT).codePoints().forEach { codePoint ->
		val keep = when (codePoint) {
			'?'.code, '!'.code, '~'.code, '/'.code, in '0'.code..'9'.code -> true
			else -> Character.isLetter(codePoint)
		}
		if (keep) {
			appendCodePoint(codePoint)
		}
	}
}

fun interface TranslationModel {
	fun translate(systemPrompt: String, userJson: String): String?
}

@Component
class OpenAiTranslationModel(
	private val chatModel: ChatModel,
	private val metrics: TranslationMetrics,
) : TranslationModel {
	private val log = LoggerFactory.getLogger(javaClass)

	override fun translate(systemPrompt: String, userJson: String): String? {
		val started = System.nanoTime()
		val response = try {
			chatModel.call(Prompt(SystemMessage(systemPrompt), UserMessage(userJson)))
		} catch (ex: RuntimeException) {
			metrics.recordOpenAiError()
			metrics.recordOpenAiDuration(System.nanoTime() - started)
			throw ex
		}
		metrics.recordOpenAiDuration(System.nanoTime() - started)
		val usage = response.metadata.usage
		val finishReason = response.result?.metadata?.finishReason ?: "unknown"
		if (usage.totalTokens > 0) {
			val nativeUsage = usage.nativeUsage as? CompletionUsage
			val cached = usage.cacheReadInputTokens
				?: nativeUsage?.promptTokensDetails()?.flatMap { it.cachedTokens() }?.orElse(null)
				?: 0L
			val reasoning = nativeUsage?.completionTokensDetails()?.flatMap { it.reasoningTokens() }?.orElse(null)
				?: 0L
			metrics.recordOpenAiUsage(
				prompt = usage.promptTokens.toLong(),
				cached = cached,
				completion = usage.completionTokens.toLong(),
				reasoning = reasoning,
				finishReason = finishReason,
			)
			log.info(
				"OpenAI usage: prompt={} (cached={}), completion={} (reasoning={}), total={}, finish={}",
				usage.promptTokens,
				cached,
				usage.completionTokens,
				reasoning,
				usage.totalTokens,
				finishReason,
			)
		} else {
			metrics.recordOpenAiUsage(0L, 0L, 0L, 0L, finishReason)
		}
		return response.result?.output?.text
	}
}

@Service
class TranslationService @Autowired constructor(
	private val model: TranslationModel,
	private val prompts: SystemPrompts,
	private val mapper: ObjectMapper,
	private val metrics: TranslationMetrics,
) {
	constructor(model: TranslationModel, prompts: SystemPrompts, mapper: ObjectMapper) :
		this(model, prompts, mapper, TranslationMetrics(SimpleMeterRegistry()))

	private data class CacheKey(val target: TargetLanguage, val normalizedText: String)
	private data class OwnedMiss(val id: Long, val key: CacheKey, val originalText: String, val future: CompletableFuture<String>)

	private val cache = Caffeine.newBuilder()
		.maximumSize(10_000)
		.expireAfterAccess(Duration.ofHours(24))
		.recordStats()
		.build<CacheKey, String>()
		.also { metrics.bindTranslationCache(it) }
	private val inFlight = ConcurrentHashMap<CacheKey, CompletableFuture<String>>()
	private val jsonReader = mapper.reader().with(
		DeserializationFeature.FAIL_ON_TRAILING_TOKENS,
		DeserializationFeature.FAIL_ON_READING_DUP_TREE_KEY,
	)
	private val fence = Regex("\\A```(?:json)?[ \\t]*\\R(.*)\\R[ \\t]*```\\z", setOf(RegexOption.DOT_MATCHES_ALL, RegexOption.IGNORE_CASE))

	fun translate(request: TranslationRequest): TranslationResponse {
		val hits = mutableMapOf<Long, String>()
		val ownedMessages = mutableListOf<TranslationMessage>()
		val ownedMisses = mutableListOf<OwnedMiss>()
		val awaited = mutableMapOf<Long, CompletableFuture<String>>()
		val reverseTarget = if (request.mode == TranslationMode.INPUT) {
			TargetLanguage.fromCode(request.source)?.takeIf { it != request.target }
		} else {
			null
		}

		try {
			for (message in request.messages) {
				if (!needsTranslation(message.text)) {
					metrics.recordMessageOutcome("bypass_non_text", request.target)
					hits[message.id] = message.text.trim()
					continue
				}
				if (isAlreadyInTargetLanguage(message.text, request.target)) {
					metrics.recordMessageOutcome("bypass_target_lang", request.target)
					hits[message.id] = message.text.trim()
					continue
				}
				val normalized = normalizeText(message.text)
				val key = normalized.takeIf { it.isNotEmpty() }?.let { CacheKey(request.target, it) }
				if (key == null) {
					metrics.recordMessageOutcome("model_miss", request.target)
					ownedMessages.add(message)
					continue
				}
				val cached = cache.getIfPresent(key)
				if (cached != null) {
					metrics.recordMessageOutcome("cache_hit", request.target)
					hits[message.id] = cached
					cacheReverseIfAbsent(reverseTarget, cached, message.text)
					continue
				}
				val candidate = CompletableFuture<String>()
				val existing = inFlight.putIfAbsent(key, candidate)
				if (existing != null) {
					metrics.recordMessageOutcome("in_flight_coalesced", request.target)
					awaited[message.id] = existing
					continue
				}
				val owned = OwnedMiss(message.id, key, message.text.trim(), candidate)
				ownedMisses.add(owned)
				// Double-check cache in case a concurrent leader populated cache and evicted inFlight
				// between our initial cache lookup and putIfAbsent.
				val raced = cache.getIfPresent(key)
				if (raced != null) {
					inFlight.remove(key, candidate)
					candidate.complete(raced)
					ownedMisses.removeLast()
					metrics.recordMessageOutcome("cache_hit", request.target)
					hits[message.id] = raced
					cacheReverseIfAbsent(reverseTarget, raced, message.text)
				} else {
					metrics.recordMessageOutcome("model_miss", request.target)
					ownedMessages.add(message)
				}
			}

			if (ownedMessages.isNotEmpty()) {
				val payload = linkedMapOf<String, String>()
				for (message in ownedMessages) {
					payload[message.id.toString()] = message.text
				}
				val userJson = mapper.writeValueAsString(payload)
				val systemPrompt = prompts.promptFor(request.target, request.source)
				val raw = try {
					model.translate(systemPrompt, userJson)
				} catch (_: RuntimeException) {
					throw badGateway()
				}
				val expectedIds = ownedMessages.mapTo(mutableSetOf()) { it.id }
				val translations = parseTranslations(raw, expectedIds)
				// Publish only after every miss has a valid translation.
				for (owned in ownedMisses) {
					val translated = translations.getValue(owned.id)
					cache.put(owned.key, translated)
					cacheReverseIfAbsent(reverseTarget, translated, owned.originalText)
					inFlight.remove(owned.key, owned.future)
					owned.future.complete(translated)
				}
				hits.putAll(translations)
			}
		} finally {
			var failure: ResponseStatusException? = null
			for (owned in ownedMisses) {
				if (!owned.future.isDone) {
					inFlight.remove(owned.key, owned.future)
					owned.future.completeExceptionally(failure ?: badGateway().also { failure = it })
				}
			}
		}

		for ((id, future) in awaited) {
			hits[id] = awaitTranslation(future)
		}

		return TranslationResponse(request.messages.map { TranslationMessage(it.id, hits.getValue(it.id)) })
	}

	private fun cacheReverseIfAbsent(reverseTarget: TargetLanguage?, translated: String, original: String) {
		if (reverseTarget == null || !needsTranslation(translated)) return
		val reverseNormalized = normalizeText(translated)
		if (reverseNormalized.isNotEmpty() && cache.asMap().putIfAbsent(CacheKey(reverseTarget, reverseNormalized), original.trim()) == null) {
			metrics.recordReverseCache(reverseTarget)
		}
	}

	private fun awaitTranslation(future: CompletableFuture<String>): String = try {
		future.get()
	} catch (_: InterruptedException) {
		Thread.currentThread().interrupt()
		throw badGateway()
	} catch (ex: ExecutionException) {
		throw (ex.cause as? ResponseStatusException) ?: badGateway()
	} catch (_: CancellationException) {
		throw badGateway()
	}

	private fun parseTranslations(raw: String?, expectedIds: Set<Long>): Map<Long, String> {
		val body = raw?.trim()?.takeIf { it.isNotEmpty() } ?: throw badGateway()
		val json = fence.matchEntire(body)?.groupValues?.get(1) ?: body
		val entries = try {
			jsonReader.readTree(json)
		} catch (_: JacksonException) {
			throw badGateway()
		}
		if (!entries.isObject || entries.size() != expectedIds.size) throw badGateway()
		val translations = mutableMapOf<Long, String>()
		for ((rawId, valueNode) in entries.properties()) {
			val id = rawId.toLongOrNull()?.takeIf { it.toString() == rawId } ?: throw badGateway()
			if (!valueNode.isString) throw badGateway()
			val text = valueNode.stringValue()
			if (text.isNullOrBlank() || id !in expectedIds || translations.put(id, text) != null) throw badGateway()
		}
		return translations
	}

	private fun badGateway() = ResponseStatusException(HttpStatus.BAD_GATEWAY, "Invalid or unavailable translation response")
}
