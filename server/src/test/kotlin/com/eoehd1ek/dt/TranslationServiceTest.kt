package com.eoehd1ek.dt

import io.micrometer.core.instrument.simple.SimpleMeterRegistry
import org.junit.jupiter.api.Test
import org.springframework.http.HttpStatus
import org.springframework.web.server.ResponseStatusException
import tools.jackson.databind.json.JsonMapper
import java.util.concurrent.CopyOnWriteArrayList
import java.util.concurrent.CountDownLatch
import java.util.concurrent.TimeUnit
import java.util.concurrent.atomic.AtomicInteger
import java.util.concurrent.atomic.AtomicReference
import kotlin.test.assertEquals
import kotlin.test.assertFailsWith
import kotlin.test.assertFalse
import kotlin.test.assertTrue

class TranslationServiceTest {
	@Test
	fun `normalizes OCR noise with lowercase folding without losing meaningful punctuation or supplementary letters`() {
		val supplementaryLetter = String(Character.toChars(0x20000))
		assertEquals("0941\u9732\u5A1C\u662F\u9ED1", normalizeText(" 09:41 \u9732\u5A1C\u662F\u9ED1... "))
		assertEquals("a1?!~/", normalizeText(" \uFF21\uFF11\uFF1F\uFF01\uFF5E\uFF0F,\u3001\t"))
		assertEquals("gg", normalizeText("GG"))
		assertEquals("\uAC00\u30AC$supplementaryLetter", normalizeText("\u1100\u1161\uFF76\uFF9E ($supplementaryLetter)"))
		assertEquals("", normalizeText(" ... () , : \u0661"))
	}

	@Test
	fun `only sends misses in compact object format and rejoins hits in original request order`() {
		val calls = mutableListOf<String>()
		val replies = ArrayDeque(listOf(
			"""{"1":"cached"}""",
			"```json\n{\"2\":\"middle\",\"3\":\"first\"}\n```",
			"""{"4":"different language"}""",
		))
		val service = TranslationService(TranslationModel { prompt, json ->
			assertTrue(prompt.contains("Target language: ${if (calls.size == 2) "ja" else "en"}"))
			assertFalse(prompt.contains("Source language:"))
			calls.add(json)
			replies.removeFirst()
		}, SystemPrompts(), JsonMapper.builder().build())

		service.translate(request(TranslationMessage(1, " 09:41 Luna\uFF1F ")))
		val batch = request(TranslationMessage(3, "Hi!"), TranslationMessage(4, "0941 luna?"), TranslationMessage(2, "New."))
		val expected = listOf(TranslationMessage(3, "first"), TranslationMessage(4, "cached"), TranslationMessage(2, "middle"))
		assertEquals(expected, service.translate(batch).translations)
		assertEquals(expected, service.translate(batch).translations)
		assertEquals("different language", service.translate(batch.copy(target = TargetLanguage.JA, messages = listOf(batch.messages[1])))
			.translations.single().text)
		assertEquals(listOf(
			"{\"1\":\" 09:41 Luna\uFF1F \"}",
			"""{"3":"Hi!","2":"New."}""",
			"""{"4":"0941 luna?"}""",
		), calls)
	}

	@Test
	fun `shares lowercase cache key while preserving original casing sent to model`() {
		val calls = mutableListOf<String>()
		val service = TranslationService(TranslationModel { _, json ->
			calls.add(json)
			"""{"1":"굿겜"}"""
		}, SystemPrompts(), JsonMapper.builder().build())

		assertEquals("굿겜", service.translate(
			TranslationRequest(TranslationMode.OCR, "en", TargetLanguage.KO, listOf(TranslationMessage(1, "GG")))
		).translations.single().text)
		assertEquals("굿겜", service.translate(
			TranslationRequest(TranslationMode.OCR, "en", TargetLanguage.KO, listOf(TranslationMessage(2, "gg")))
		).translations.single().text)
		assertEquals(listOf("""{"1":"GG"}"""), calls)
	}

	@Test
	fun `passes source language hint to model without breaking auto mode`() {
		val seenPrompts = mutableListOf<String>()
		val service = TranslationService(TranslationModel { prompt, _ ->
			seenPrompts.add(prompt)
			"""{"1":"눈"}"""
		}, SystemPrompts(), JsonMapper.builder().build())

		service.translate(TranslationRequest(TranslationMode.OCR, "ja", TargetLanguage.KO, listOf(TranslationMessage(1, "雪"))))
		service.translate(TranslationRequest(TranslationMode.OCR, "auto", TargetLanguage.EN, listOf(TranslationMessage(1, "雪"))))

		assertTrue(seenPrompts[0].endsWith("\nSource language: ja"))
		assertFalse("Source language:" in seenPrompts[1])
	}

	@Test
	fun `bypasses model for punctuation numbers timestamps and slash commands`() {
		val mapper = JsonMapper.builder().build()
		val calls = mutableListOf<String>()
		val service = TranslationService(TranslationModel { _, json ->
			calls.add(json)
			"""{"6":"lol"}"""
		}, SystemPrompts(), mapper)

		val response = service.translate(
			request(
				TranslationMessage(1, "..."),
				TranslationMessage(2, ","),
				TranslationMessage(3, " 12:33 "),
				TranslationMessage(4, "???"),
				TranslationMessage(5, "/help"),
				TranslationMessage(6, "\u314B\u314B"),
				TranslationMessage(7, "100%"),
			),
		)

		assertEquals(
			listOf(
				TranslationMessage(1, "..."),
				TranslationMessage(2, ","),
				TranslationMessage(3, "12:33"),
				TranslationMessage(4, "???"),
				TranslationMessage(5, "/help"),
				TranslationMessage(6, "lol"),
				TranslationMessage(7, "100%"),
			),
			response.translations,
		)
		assertEquals(listOf("""{"6":"ㅋㅋ"}"""), calls)

		// Purely non-translatable batch makes zero upstream calls.
		val pureSymbols = service.translate(request(TranslationMessage(10, "09:41"), TranslationMessage(11, "!")))
		assertEquals(listOf(TranslationMessage(10, "09:41"), TranslationMessage(11, "!")), pureSymbols.translations)
		assertEquals(1, calls.size)
	}

	@Test
	fun `bypasses model for messages already in KO or JA except Korean OCR correction candidates`() {
		val calls = mutableListOf<String>()
		val service = TranslationService(TranslationModel { _, json ->
			calls.add(json)
			when {
				"연구실" in json -> """{"2":"연금실 갔어","3":"리엔 흑막?","4":"루나 굿겜"}"""
				else -> """{"2":"ルナは黒"}"""
			}
		}, SystemPrompts(), JsonMapper.builder().build())

		val koResponse = service.translate(
			TranslationRequest(
				TranslationMode.OCR,
				"zh-CN",
				TargetLanguage.KO,
				listOf(
					TranslationMessage(1, "09:41 나 보일러실이었음"),
					TranslationMessage(2, "연구실 갔어"),
					TranslationMessage(3, "리안 흑막?"),
					TranslationMessage(4, "루나 gg"),
					TranslationMessage(5, "ㅋㅋㅋ"),
				),
			),
		)
		assertEquals(
			listOf(
				TranslationMessage(1, "09:41 나 보일러실이었음"),
				TranslationMessage(2, "연금실 갔어"),
				TranslationMessage(3, "리엔 흑막?"),
				TranslationMessage(4, "루나 굿겜"),
				TranslationMessage(5, "ㅋㅋㅋ"),
			),
			koResponse.translations,
		)

		val jaResponse = service.translate(
			TranslationRequest(
				TranslationMode.OCR,
				"zh-CN",
				TargetLanguage.JA,
				listOf(
					TranslationMessage(1, "センターホールです"),
					TranslationMessage(2, "露娜是黑"),
					TranslationMessage(3, "ボイラー室にいた"),
				),
			),
		)
		assertEquals(
			listOf(
				TranslationMessage(1, "センターホールです"),
				TranslationMessage(2, "ルナは黒"),
				TranslationMessage(3, "ボイラー室にいた"),
			),
			jaResponse.translations,
		)

		assertEquals(
			listOf(
				"""{"2":"연구실 갔어","3":"리안 흑막?","4":"루나 gg"}""",
				"""{"2":"露娜是黑"}""",
			),
			calls,
		)
		// ZH/EN are intentionally never bypassed as already-in-target.
		assertFalse(isAlreadyInTargetLanguage("露娜是黑", TargetLanguage.ZH_CN))
		assertFalse(isAlreadyInTargetLanguage("露娜是黑", TargetLanguage.ZH_TW))
		assertFalse(isAlreadyInTargetLanguage("Luna is Shadow", TargetLanguage.EN))
	}

	@Test
	fun `reverse-caches INPUT translations without overwriting existing entries`() {
		val calls = mutableListOf<String>()
		val service = TranslationService(TranslationModel { _, json ->
			calls.add(json)
			when (calls.size) {
				1 -> """{"1":"我在锅炉房"}"""
				2 -> """{"1":"보일러실임"}"""
				else -> """{"1":"锅炉房"}"""
			}
		}, SystemPrompts(), JsonMapper.builder().build())

		// 1) INPUT KO -> ZH_CN caches reverse ZH_CN -> KO
		val sent = service.translate(
			TranslationRequest(TranslationMode.INPUT, "ko", TargetLanguage.ZH_CN, listOf(TranslationMessage(1, "나 보일러실")))
		)
		assertEquals("我在锅炉房", sent.translations.single().text)

		// Subsequent OCR ZH_CN -> KO hits reverse cache with zero model calls
		val ocrEcho = service.translate(
			TranslationRequest(TranslationMode.OCR, "zh-CN", TargetLanguage.KO, listOf(TranslationMessage(2, "我在锅炉房")))
		)
		assertEquals("나 보일러실", ocrEcho.translations.single().text)
		assertEquals(1, calls.size)

		// 2) Existing OCR translation is NOT overwritten by a later INPUT reverse-cache
		val existingOcr = service.translate(
			TranslationRequest(TranslationMode.OCR, "zh-CN", TargetLanguage.KO, listOf(TranslationMessage(1, "锅炉房")))
		)
		assertEquals("보일러실임", existingOcr.translations.single().text)
		service.translate(
			TranslationRequest(TranslationMode.INPUT, "ko", TargetLanguage.ZH_CN, listOf(TranslationMessage(1, "내 개인 표현")))
		)
		val preserved = service.translate(
			TranslationRequest(TranslationMode.OCR, "zh-CN", TargetLanguage.KO, listOf(TranslationMessage(3, "锅炉房")))
		)
		assertEquals("보일러실임", preserved.translations.single().text)
		assertEquals(3, calls.size)
	}

	@Test
	fun `deduplicates identical normalized keys within a single batch`() {
		val mapper = JsonMapper.builder().build()
		val calls = mutableListOf<String>()
		val service = TranslationService(TranslationModel { _, json ->
			calls.add(json)
			"""{"1":"Luna is killer"}"""
		}, SystemPrompts(), mapper)

		val response = service.translate(
			TranslationRequest(
				TranslationMode.OCR,
				"zh-CN",
				TargetLanguage.KO,
				listOf(
					TranslationMessage(1, " 09:41 \u9732\u5A1C\u662F\u9ED1... "),
					TranslationMessage(2, "0941 \u9732\u5A1C\u662F\u9ED1"),
				),
			),
		)

		assertEquals(
			listOf(TranslationMessage(1, "Luna is killer"), TranslationMessage(2, "Luna is killer")),
			response.translations,
		)
		assertEquals(1, calls.size)
		assertEquals("""{"1":" 09:41 露娜是黑... "}""", calls.single())
	}

	@Test
	fun `coalesces four concurrent identical requests into a single model call`() {
		val mapper = JsonMapper.builder().build()
		val calls = AtomicInteger(0)
		val leaderEntered = CountDownLatch(1)
		val releaseLeader = CountDownLatch(1)
		val service = TranslationService(TranslationModel { _, json ->
			calls.incrementAndGet()
			leaderEntered.countDown()
			assertTrue(releaseLeader.await(5, TimeUnit.SECONDS))
			val batch = mapper.readTree(json)
			val out = linkedMapOf<String, String>()
			for ((id, textNode) in batch.properties()) {
				out[id] = "translated:${normalizeText(textNode.stringValue()!!)}"
			}
			mapper.writeValueAsString(out)
		}, SystemPrompts(), mapper)

		val variants = listOf(
			TranslationRequest(TranslationMode.OCR, "zh-CN", TargetLanguage.KO, listOf(TranslationMessage(10, " 09:41 \u9732\u5A1C\u662F\u9ED1... "))),
			TranslationRequest(TranslationMode.OCR, "zh-CN", TargetLanguage.KO, listOf(TranslationMessage(20, "0941 \u9732\u5A1C\u662F\u9ED1"))),
			TranslationRequest(TranslationMode.OCR, "zh-CN", TargetLanguage.KO, listOf(TranslationMessage(30, "09:41 \u9732\u5A1C\u662F\u9ED1."))),
			TranslationRequest(TranslationMode.OCR, "zh-CN", TargetLanguage.KO, listOf(TranslationMessage(40, "0941\u9732\u5A1C\u662F\u9ED1,"))),
		)
		val results = arrayOfNulls<TranslationResponse>(variants.size)
		val errors = CopyOnWriteArrayList<Throwable>()

		val leader = Thread {
			try {
				results[0] = service.translate(variants[0])
			} catch (t: Throwable) {
				errors.add(t)
			}
		}
		leader.start()
		assertTrue(leaderEntered.await(5, TimeUnit.SECONDS))

		val followers = (1 until variants.size).map { idx ->
			Thread {
				try {
					results[idx] = service.translate(variants[idx])
				} catch (t: Throwable) {
					errors.add(t)
				}
			}.also { it.start() }
		}
		followers.forEach { awaitState(it, Thread.State.WAITING) }

		releaseLeader.countDown()
		leader.join(5_000)
		followers.forEach { it.join(5_000) }

		assertEquals(emptyList(), errors)
		assertEquals(1, calls.get())
		variants.forEachIndexed { idx, req ->
			assertEquals(
				listOf(TranslationMessage(req.messages.single().id, "translated:0941\u9732\u5A1C\u662F\u9ED1")),
				results[idx]?.translations,
			)
		}

		// Subsequent request hits cache directly without another model call.
		val cached = service.translate(variants[1])
		assertEquals("translated:0941\u9732\u5A1C\u662F\u9ED1", cached.translations.single().text)
		assertEquals(1, calls.get())
	}

	@Test
	fun `partially overlapping concurrent batches only send unowned misses and do not deadlock`() {
		val mapper = JsonMapper.builder().build()
		val sentBatches = CopyOnWriteArrayList<List<String>>()
		val firstEntered = CountDownLatch(1)
		val secondEntered = CountDownLatch(1)
		val releaseFirst = CountDownLatch(1)
		val service = TranslationService(TranslationModel { _, json ->
			val batch = mapper.readTree(json)
			val texts = batch.properties().map { it.value.stringValue()!! }
			sentBatches.add(texts)
			if ("A" in texts) {
				firstEntered.countDown()
				assertTrue(releaseFirst.await(5, TimeUnit.SECONDS))
			} else {
				secondEntered.countDown()
			}
			val out = linkedMapOf<String, String>()
			for ((id, textNode) in batch.properties()) {
				out[id] = "tr-${textNode.stringValue()}"
			}
			mapper.writeValueAsString(out)
		}, SystemPrompts(), mapper)

		val firstResult = AtomicReference<TranslationResponse>()
		val secondResult = AtomicReference<TranslationResponse>()
		val errors = CopyOnWriteArrayList<Throwable>()

		val first = Thread {
			try {
				firstResult.set(service.translate(request(TranslationMessage(1, "A"), TranslationMessage(2, "B"))))
			} catch (t: Throwable) {
				errors.add(t)
			}
		}
		first.start()
		assertTrue(firstEntered.await(5, TimeUnit.SECONDS))

		val second = Thread {
			try {
				secondResult.set(service.translate(request(TranslationMessage(10, "B"), TranslationMessage(11, "C"))))
			} catch (t: Throwable) {
				errors.add(t)
			}
		}
		second.start()
		assertTrue(secondEntered.await(5, TimeUnit.SECONDS))
		awaitState(second, Thread.State.WAITING)

		releaseFirst.countDown()
		first.join(5_000)
		second.join(5_000)

		assertEquals(emptyList(), errors)
		assertEquals(listOf(listOf("A", "B"), listOf("C")), sentBatches)
		assertEquals(listOf(TranslationMessage(1, "tr-A"), TranslationMessage(2, "tr-B")), firstResult.get().translations)
		assertEquals(listOf(TranslationMessage(10, "tr-B"), TranslationMessage(11, "tr-C")), secondResult.get().translations)
	}

	@Test
	fun `in-flight failure propagates 502 to waiters and evicts key so retry succeeds`() {
		val mapper = JsonMapper.builder().build()
		val attempt = AtomicInteger(0)
		val leaderEntered = CountDownLatch(1)
		val releaseLeader = CountDownLatch(1)
		val service = TranslationService(TranslationModel { _, _ ->
			if (attempt.incrementAndGet() == 1) {
				leaderEntered.countDown()
				assertTrue(releaseLeader.await(5, TimeUnit.SECONDS))
				error("upstream down")
			}
			"""{"3":"recovered"}"""
		}, SystemPrompts(), mapper)

		val leaderError = AtomicReference<Throwable>()
		val followerError = AtomicReference<Throwable>()

		val leader = Thread {
			try {
				service.translate(request(TranslationMessage(1, "retry me")))
			} catch (t: Throwable) {
				leaderError.set(t)
			}
		}
		leader.start()
		assertTrue(leaderEntered.await(5, TimeUnit.SECONDS))

		val follower = Thread {
			try {
				service.translate(request(TranslationMessage(2, "retry me")))
			} catch (t: Throwable) {
				followerError.set(t)
			}
		}
		follower.start()
		awaitState(follower, Thread.State.WAITING)

		releaseLeader.countDown()
		leader.join(5_000)
		follower.join(5_000)

		val leaderEx = leaderError.get() as? ResponseStatusException
		val followerEx = followerError.get() as? ResponseStatusException
		assertEquals(HttpStatus.BAD_GATEWAY, leaderEx?.statusCode)
		assertEquals(HttpStatus.BAD_GATEWAY, followerEx?.statusCode)

		val retried = service.translate(request(TranslationMessage(3, "retry me")))
		assertEquals(listOf(TranslationMessage(3, "recovered")), retried.translations)
		assertEquals(2, attempt.get())
	}

	@Test
	fun `invalid upstream response on leader fails waiters with 502 and does not cache`() {
		val mapper = JsonMapper.builder().build()
		val attempt = AtomicInteger(0)
		val leaderEntered = CountDownLatch(1)
		val releaseLeader = CountDownLatch(1)
		val service = TranslationService(TranslationModel { _, _ ->
			if (attempt.incrementAndGet() == 1) {
				leaderEntered.countDown()
				assertTrue(releaseLeader.await(5, TimeUnit.SECONDS))
				"""{"1":" "}"""
			} else {
				"""{"3":"valid"}"""
			}
		}, SystemPrompts(), mapper)

		val followerError = AtomicReference<Throwable>()
		val leader = Thread {
			assertFailsWith<ResponseStatusException> {
				service.translate(request(TranslationMessage(1, "blank reply")))
			}
		}
		leader.start()
		assertTrue(leaderEntered.await(5, TimeUnit.SECONDS))

		val follower = Thread {
			try {
				service.translate(request(TranslationMessage(2, "blank reply")))
			} catch (t: Throwable) {
				followerError.set(t)
			}
		}
		follower.start()
		awaitState(follower, Thread.State.WAITING)

		releaseLeader.countDown()
		leader.join(5_000)
		follower.join(5_000)

		assertEquals(HttpStatus.BAD_GATEWAY, (followerError.get() as? ResponseStatusException)?.statusCode)
		assertEquals("valid", service.translate(request(TranslationMessage(3, "blank reply"))).translations.single().text)
		assertEquals(2, attempt.get())
	}

	@Test
	fun `rejects non-canonical id keys non-string values and array replies with 502`() {
		val mapper = JsonMapper.builder().build()
		val invalidReplies = listOf(
			"""{"01":"padded"}""",
			"""{"+1":"signed"}""",
			"""{"1":123}""",
			"""[{"id":1,"text":"array"}]""",
		)
		for (badReply in invalidReplies) {
			val service = TranslationService(TranslationModel { _, _ -> badReply }, SystemPrompts(), mapper)
			val ex = assertFailsWith<ResponseStatusException> {
				service.translate(request(TranslationMessage(1, "hello")))
			}
			assertEquals(HttpStatus.BAD_GATEWAY, ex.statusCode)
		}
	}

	@Test
	fun `records translation outcome reverse cache and OpenAI token metrics`() {
		val registry = SimpleMeterRegistry()
		val metrics = TranslationMetrics(registry)
		val service = TranslationService(
			TranslationModel { _, json ->
				if ("나 보일러실" in json) """{"1":"我在锅炉房"}""" else """{"1":"루나 블랙"}"""
			},
			SystemPrompts(),
			JsonMapper.builder().build(),
			metrics,
		)

		service.translate(
			TranslationRequest(
				TranslationMode.OCR,
				"zh-CN",
				TargetLanguage.KO,
				listOf(
					TranslationMessage(1, "露娜是黑"),
					TranslationMessage(2, "12:33"),
					TranslationMessage(3, "확백임"),
				),
			),
		)
		// Second call hits Caffeine cache
		service.translate(
			TranslationRequest(TranslationMode.OCR, "zh-CN", TargetLanguage.KO, listOf(TranslationMessage(1, "露娜是黑"))),
		)
		// INPUT call populates reverse cache
		service.translate(
			TranslationRequest(TranslationMode.INPUT, "ko", TargetLanguage.ZH_CN, listOf(TranslationMessage(1, "나 보일러실"))),
		)
		metrics.recordOpenAiUsage(prompt = 2679, cached = 2651, completion = 42, reasoning = 0, finishReason = "stop")

		assertEquals(1.0, registry.get("dt.translation.messages").tags("outcome", "model_miss", "target", "ko").counter().count())
		assertEquals(1.0, registry.get("dt.translation.messages").tags("outcome", "bypass_non_text", "target", "ko").counter().count())
		assertEquals(1.0, registry.get("dt.translation.messages").tags("outcome", "bypass_target_lang", "target", "ko").counter().count())
		assertEquals(1.0, registry.get("dt.translation.messages").tags("outcome", "cache_hit", "target", "ko").counter().count())
		assertEquals(1.0, registry.get("dt.translation.reverse.cache").tags("target", "ko").counter().count())
		assertEquals(2679.0, registry.get("dt.openai.tokens").tags("type", "prompt").counter().count())
		assertEquals(2651.0, registry.get("dt.openai.tokens").tags("type", "cached").counter().count())
		assertEquals(28.0, registry.get("dt.openai.tokens").tags("type", "uncached_prompt").counter().count())
		assertEquals(42.0, registry.get("dt.openai.tokens").tags("type", "completion").counter().count())
		assertEquals(1.0, registry.get("dt.openai.calls").tags("finish", "stop").counter().count())
	}

	private fun awaitState(thread: Thread, expected: Thread.State) {
		val deadline = System.nanoTime() + TimeUnit.SECONDS.toNanos(5)
		while (thread.state != expected && System.nanoTime() < deadline) {
			Thread.sleep(5)
		}
		assertEquals(expected, thread.state)
	}

	private fun request(vararg messages: TranslationMessage) =
		TranslationRequest(TranslationMode.OCR, "auto", TargetLanguage.EN, messages.toList())
}
