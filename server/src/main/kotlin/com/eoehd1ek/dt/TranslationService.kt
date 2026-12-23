package com.eoehd1ek.dt

import com.github.benmanes.caffeine.cache.Caffeine
import com.openai.models.completions.CompletionUsage
import org.slf4j.LoggerFactory
import org.springframework.ai.chat.messages.SystemMessage
import org.springframework.ai.chat.messages.UserMessage
import org.springframework.ai.chat.model.ChatModel
import org.springframework.ai.chat.prompt.Prompt
import org.springframework.http.HttpStatus
import org.springframework.stereotype.Component
import org.springframework.stereotype.Service
import org.springframework.web.server.ResponseStatusException
import tools.jackson.core.JacksonException
import tools.jackson.databind.DeserializationFeature
import tools.jackson.databind.ObjectMapper
import java.text.Normalizer
import java.time.Duration

internal fun normalizeText(text: String): String = buildString {
	Normalizer.normalize(text.trim(), Normalizer.Form.NFKC).codePoints().forEach { codePoint ->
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
class OpenAiTranslationModel(private val chatModel: ChatModel) : TranslationModel {
	private val log = LoggerFactory.getLogger(javaClass)

	override fun translate(systemPrompt: String, userJson: String): String? {
		val response = chatModel.call(Prompt(SystemMessage(systemPrompt), UserMessage(userJson)))
		val usage = response.metadata.usage
		if (usage.totalTokens > 0) {
			val nativeUsage = usage.nativeUsage as? CompletionUsage
			val cached = usage.cacheReadInputTokens
				?: nativeUsage?.promptTokensDetails()?.flatMap { it.cachedTokens() }?.orElse(null)
				?: 0L
			val reasoning = nativeUsage?.completionTokensDetails()?.flatMap { it.reasoningTokens() }?.orElse(null)
				?: 0L
			val finishReason = response.result?.metadata?.finishReason ?: "unknown"
			log.info(
				"OpenAI usage: prompt={} (cached={}), completion={} (reasoning={}), total={}, finish={}",
				usage.promptTokens,
				cached,
				usage.completionTokens,
				reasoning,
				usage.totalTokens,
				finishReason,
			)
		}
		return response.result?.output?.text
	}
}

@Service
class TranslationService(
	private val model: TranslationModel,
	private val prompts: SystemPrompts,
	private val mapper: ObjectMapper,
) {
	private data class CacheKey(val target: TargetLanguage, val normalizedText: String)

	private val cache = Caffeine.newBuilder()
		.maximumSize(10_000)
		.expireAfterAccess(Duration.ofHours(24))
		.build<CacheKey, String>()
	private val jsonReader = mapper.reader().with(
		DeserializationFeature.FAIL_ON_TRAILING_TOKENS,
		DeserializationFeature.FAIL_ON_READING_DUP_TREE_KEY,
	)
	private val fence = Regex("\\A```(?:json)?[ \\t]*\\R(.*)\\R[ \\t]*```\\z", setOf(RegexOption.DOT_MATCHES_ALL, RegexOption.IGNORE_CASE))

	fun translate(request: TranslationRequest): TranslationResponse {
		val hits = mutableMapOf<Long, String>()
		val misses = mutableListOf<TranslationMessage>()
		val missKeys = mutableMapOf<Long, CacheKey>()
		for (message in request.messages) {
			val normalized = normalizeText(message.text)
			val key = normalized.takeIf { it.isNotEmpty() }?.let { CacheKey(request.target, it) }
			val cached = key?.let { cache.getIfPresent(it) }
			if (cached != null) {
				hits[message.id] = cached
			} else {
				misses.add(message)
				if (key != null) missKeys[message.id] = key
			}
		}

		if (misses.isNotEmpty()) {
			val userJson = mapper.writeValueAsString(misses)
			val systemPrompt = prompts[request.target]
			val raw = try {
				model.translate(systemPrompt, userJson)
			} catch (_: RuntimeException) {
				throw badGateway()
			}
			val expectedIds = misses.mapTo(mutableSetOf()) { it.id }
			val translations = parseTranslations(raw, expectedIds)
			// Publish only after every miss has a valid translation.
			missKeys.forEach { (id, key) -> cache.put(key, translations.getValue(id)) }
			hits.putAll(translations)
		}
		return TranslationResponse(request.messages.map { TranslationMessage(it.id, hits.getValue(it.id)) })
	}

	private fun parseTranslations(raw: String?, expectedIds: Set<Long>): Map<Long, String> {
		val body = raw?.trim()?.takeIf { it.isNotEmpty() } ?: throw badGateway()
		val json = fence.matchEntire(body)?.groupValues?.get(1) ?: body
		val entries = try {
			jsonReader.readTree(json)
		} catch (_: JacksonException) {
			throw badGateway()
		}
		if (!entries.isArray || entries.size() != expectedIds.size) throw badGateway()
		val translations = mutableMapOf<Long, String>()
		for (entry in entries) {
			val idNode = entry.path("id")
			val text = entry.path("text").stringValue()
			if (!idNode.isIntegralNumber || !idNode.canConvertToLong() || text.isNullOrBlank()) throw badGateway()
			val id = idNode.longValue()
			if (id !in expectedIds || translations.put(id, text) != null) throw badGateway()
		}
		return translations
	}

	private fun badGateway() = ResponseStatusException(HttpStatus.BAD_GATEWAY, "Invalid or unavailable translation response")
}
