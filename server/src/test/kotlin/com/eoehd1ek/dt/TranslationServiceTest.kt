package com.eoehd1ek.dt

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
import kotlin.test.assertTrue

class TranslationServiceTest {
	@Test
	fun `normalizes OCR noise without losing meaningful punctuation or supplementary letters`() {
		val supplementaryLetter = String(Character.toChars(0x20000))
		assertEquals("0941\u9732\u5A1C\u662F\u9ED1", normalizeText(" 09:41 \u9732\u5A1C\u662F\u9ED1... "))
		assertEquals("A1?!~/", normalizeText(" \uFF21\uFF11\uFF1F\uFF01\uFF5E\uFF0F,\u3001\t"))
		assertEquals("\uAC00\u30AC$supplementaryLetter", normalizeText("\u1100\u1161\uFF76\uFF9E ($supplementaryLetter)"))
		assertEquals("", normalizeText(" ... () , : \u0661"))
	}

	@Test
	fun `only sends misses and rejoins hits in original request order`() {
		val calls = mutableListOf<String>()
		val replies = ArrayDeque(listOf(
			"""[{"id":1,"text":"cached"}]""",
			"```json\n[{\"id\":2,\"text\":\"middle\"},{\"id\":3,\"text\":\"first\"}]\n```",
			"""[{"id":4,"text":"different language"}]""",
		))
		val service = TranslationService(TranslationModel { prompt, json ->
			assertTrue(prompt.contains("Target language: ${if (calls.size == 2) "ja" else "en"}"))
			calls.add(json)
			replies.removeFirst()
		}, SystemPrompts(), JsonMapper.builder().build())

		service.translate(request(TranslationMessage(1, " 09:41 Luna\uFF1F ")))
		val batch = request(TranslationMessage(3, "Hi!"), TranslationMessage(4, "0941 Luna?"), TranslationMessage(2, "New."))
		val expected = listOf(TranslationMessage(3, "first"), TranslationMessage(4, "cached"), TranslationMessage(2, "middle"))
		assertEquals(expected, service.translate(batch).translations)
		assertEquals(expected, service.translate(batch).translations)
		assertEquals("different language", service.translate(batch.copy(target = TargetLanguage.JA, messages = listOf(batch.messages[1])))
			.translations.single().text)
		assertEquals(listOf(
			"[{\"id\":1,\"text\":\" 09:41 Luna\uFF1F \"}]",
			"""[{"id":3,"text":"Hi!"},{"id":2,"text":"New."}]""",
			"""[{"id":4,"text":"0941 Luna?"}]""",
		), calls)
	}

	@Test
	fun `bypasses model for punctuation numbers timestamps and slash commands`() {
		val mapper = JsonMapper.builder().build()
		val calls = mutableListOf<String>()
		val service = TranslationService(TranslationModel { _, json ->
			calls.add(json)
			"""[{"id":6,"text":"lol"}]"""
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
		assertEquals(listOf("""[{"id":6,"text":"ㅋㅋ"}]"""), calls)

		// Purely non-translatable batch makes zero upstream calls.
		val pureSymbols = service.translate(request(TranslationMessage(10, "09:41"), TranslationMessage(11, "!")))
		assertEquals(listOf(TranslationMessage(10, "09:41"), TranslationMessage(11, "!")), pureSymbols.translations)
		assertEquals(1, calls.size)
	}

	@Test
	fun `deduplicates identical normalized keys within a single batch`() {
		val mapper = JsonMapper.builder().build()
		val calls = mutableListOf<String>()
		val service = TranslationService(TranslationModel { _, json ->
			calls.add(json)
			"""[{"id":1,"text":"Luna is killer"}]"""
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
		assertEquals("""[{"id":1,"text":" 09:41 露娜是黑... "}]""", calls.single())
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
			mapper.writeValueAsString(
				batch.iterator().asSequence()
					.map { TranslationMessage(it.path("id").longValue(), "translated:${normalizeText(it.path("text").stringValue()!!)}") }
					.toList(),
			)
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
			val texts = batch.iterator().asSequence().map { it.path("text").stringValue()!! }.toList()
			sentBatches.add(texts)
			if ("A" in texts) {
				firstEntered.countDown()
				assertTrue(releaseFirst.await(5, TimeUnit.SECONDS))
			} else {
				secondEntered.countDown()
			}
			mapper.writeValueAsString(
				batch.iterator().asSequence()
					.map { TranslationMessage(it.path("id").longValue(), "tr-${it.path("text").stringValue()}") }
					.toList(),
			)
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
			"""[{"id":3,"text":"recovered"}]"""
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
				"""[{"id":1,"text":" "}]"""
			} else {
				"""[{"id":3,"text":"valid"}]"""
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
