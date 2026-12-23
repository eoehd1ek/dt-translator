package com.eoehd1ek.dt

import org.junit.jupiter.api.Test
import tools.jackson.databind.json.JsonMapper
import kotlin.test.assertEquals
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
		val batch = request(TranslationMessage(3, "!"), TranslationMessage(4, "0941 Luna?"), TranslationMessage(2, "New."))
		val expected = listOf(TranslationMessage(3, "first"), TranslationMessage(4, "cached"), TranslationMessage(2, "middle"))
		assertEquals(expected, service.translate(batch).translations)
		assertEquals(expected, service.translate(batch).translations)
		assertEquals("different language", service.translate(batch.copy(target = TargetLanguage.JA, messages = listOf(batch.messages[1])))
			.translations.single().text)
		assertEquals(listOf(
			"[{\"id\":1,\"text\":\" 09:41 Luna\uFF1F \"}]",
			"""[{"id":3,"text":"!"},{"id":2,"text":"New."}]""",
			"""[{"id":4,"text":"0941 Luna?"}]""",
		), calls)
	}

	@Test
	fun `does not cache distinct messages that both normalize to an empty key`() {
		val mapper = JsonMapper.builder().build()
		var calls = 0
		val service = TranslationService(TranslationModel { _, json ->
			calls++
			json
		}, SystemPrompts(), mapper)
		assertEquals("...", service.translate(request(TranslationMessage(1, "..."))).translations.single().text)
		assertEquals(",", service.translate(request(TranslationMessage(2, ","))).translations.single().text)
		assertEquals(2, calls)
	}

	private fun request(vararg messages: TranslationMessage) =
		TranslationRequest(TranslationMode.OCR, "auto", TargetLanguage.EN, messages.toList())
}
