package com.eoehd1ek.dt

import com.fasterxml.jackson.annotation.JsonIgnore
import com.fasterxml.jackson.annotation.JsonValue
import jakarta.validation.Valid
import jakarta.validation.constraints.AssertTrue
import jakarta.validation.constraints.NotBlank
import jakarta.validation.constraints.NotNull
import jakarta.validation.constraints.Pattern
import jakarta.validation.constraints.Size

enum class TargetLanguage(@get:JsonValue val code: String, val glossaryKey: String) {
	KO("ko", "ko"), EN("en", "en"), ZH_CN("zh-CN", "zh_cn"), ZH_TW("zh-TW", "zh_tw"), JA("ja", "ja");

	companion object {
		fun fromCode(code: String): TargetLanguage? = entries.firstOrNull { it.code == code }
	}
}

enum class TranslationMode { OCR, INPUT }

data class TranslationRequest(
	val mode: TranslationMode,
	@field:Pattern(regexp = "auto|ko|zh-CN|zh-TW|ja|en") val source: String,
	val target: TargetLanguage,
	@field:Size(min = 1, max = 20) val messages: List<@NotNull @Valid TranslationMessage>,
) {
	@get:JsonIgnore
	@get:AssertTrue(message = "combined message text must not exceed 1000 characters")
	val withinTotalTextLimit: Boolean
		get() = messages.sumOf { message: TranslationMessage? -> message?.text?.characterCount() ?: 0 } <= 1_000

	@get:JsonIgnore
	@get:AssertTrue(message = "message ids must be unique")
	val uniqueIds: Boolean
		get() = messages.map { message: TranslationMessage? -> message?.id }.toSet().size == messages.size
}

data class TranslationMessage(val id: Long, @field:NotBlank val text: String) {
	@get:JsonIgnore
	@get:AssertTrue(message = "message text must not exceed 200 characters")
	val withinTextLimit: Boolean
		get() = text.characterCount() <= 200
}

data class TranslationResponse(val translations: List<TranslationMessage>)

private fun String.characterCount(): Int = codePointCount(0, length)
