package com.eoehd1ek.dt

import jakarta.validation.Valid
import org.springframework.web.bind.annotation.PostMapping
import org.springframework.web.bind.annotation.RequestBody
import org.springframework.web.bind.annotation.RestController

@RestController
class TranslationController(private val service: TranslationService) {
	@PostMapping(PATH)
	fun translate(@RequestBody @Valid request: TranslationRequest): TranslationResponse = service.translate(request)

	companion object {
		const val PATH = "/api/v1/translate"
	}
}
