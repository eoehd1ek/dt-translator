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
			TargetLanguage.KO to "casual Korean",
			TargetLanguage.EN to "casual English",
			TargetLanguage.ZH_CN to "Simplified Chinese",
			TargetLanguage.ZH_TW to "Traditional Chinese",
			TargetLanguage.JA to "Japanese lobby chat",
		)
		val sharedPrefixes = mutableSetOf<String>()
		for ((target, rule) in expectedRules) {
			val prompt = prompts[target]
			assertSame(prompt, prompts[target])
			val prefix = prompt.substringBefore("Target language:")
			val suffix = prompt.substringAfter("Target language:")
			sharedPrefixes.add(prefix)
			assertTrue("Deadly Trick" in prefix.substringBefore("[characters]"))
			val charactersSection = prefix.substringAfter("[characters]").substringBefore("[locations]")
			val locationsSection = prefix.substringAfter("[locations]").substringBefore("[terms]")
			val termsSection = prefix.substringAfter("[terms]")
			assertTrue("ko|en|zh|ja|note" in charactersSection)
			assertTrue("\n루나|Luna|露娜|ルナ\n" in charactersSection)
			assertTrue("|Computer Room / PC Room|" in locationsSection)
			assertTrue("\n확백|Confirmed White / Hard Clear|" in termsSection)
			assertTrue("Fix Korean OCR typo" in charactersSection)
			assertTrue("en: " !in prefix)
			assertTrue(suffix.startsWith(" ${target.code}"))
			assertTrue(rule in suffix)
			assertEquals(listOf(rule), expectedRules.values.filter { it in suffix })
			assertSame(prompt, prompts.promptFor(target, "auto"))
			assertTrue("Source language:" !in prompt)
			val withSource = prompts.promptFor(target, "zh-CN")
			assertSame(withSource, prompts.promptFor(target, "zh-CN"))
			assertEquals(prefix, withSource.substringBefore("Target language:"))
			assertTrue(withSource.endsWith("\nSource language: zh-CN"))
		}
		assertEquals(1, sharedPrefixes.size)
	}
}
