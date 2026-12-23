package com.eoehd1ek.dt

import org.junit.jupiter.api.Test
import kotlin.test.assertEquals
import kotlin.test.assertSame
import kotlin.test.assertTrue

class SystemPromptsTest {
	@Test
	fun `builds a stable prompt per supported target from all four glossary sections`() {
		val prompts = SystemPrompts()
		val expectedRules = mapOf(
			TargetLanguage.KO to "\uBC18\uB9D0/\uAD6C\uC5B4\uCCB4",
			TargetLanguage.EN to "Social Deduction",
			TargetLanguage.ZH_CN to "\uAC04\uCCB4 \uC911\uAD6D\uC5B4",
			TargetLanguage.ZH_TW to "\uBC88\uCCB4 \uC911\uAD6D\uC5B4",
			TargetLanguage.JA to "\u301C\u3067\u3059/\u301C\u307E\u3059",
		)
		val sharedPrefixes = mutableSetOf<String>()
		for ((target, rule) in expectedRules) {
			val prompt = prompts[target]
			assertSame(prompt, prompts[target])
			val prefix = prompt.substringBefore("Target language:")
			val suffix = prompt.substringAfter("Target language:")
			sharedPrefixes.add(prefix)
			assertTrue("Deadly Trick" in prefix.substringBefore("[characters]"))
			assertTrue("en: Luna" in prefix.substringAfter("[characters]").substringBefore("[locations]"))
			assertTrue("en: Computer Room / PC Room" in prefix.substringAfter("[locations]").substringBefore("[terms]"))
			assertTrue("en: Confirmed White(Hard Clear)" in prefix.substringAfter("[terms]"))
			assertTrue("note: " in prefix)
			assertTrue(suffix.startsWith(" ${target.code}"))
			assertTrue(rule in suffix)
			assertEquals(listOf(rule), expectedRules.values.filter { it in suffix })
		}
		assertEquals(1, sharedPrefixes.size)
	}
}
