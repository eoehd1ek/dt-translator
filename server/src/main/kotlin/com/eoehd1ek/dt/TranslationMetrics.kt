package com.eoehd1ek.dt

import com.github.benmanes.caffeine.cache.Cache
import io.micrometer.core.instrument.Gauge
import io.micrometer.core.instrument.MeterRegistry
import io.micrometer.core.instrument.Timer
import io.micrometer.core.instrument.binder.cache.CaffeineCacheMetrics
import org.springframework.stereotype.Component
import java.time.Duration

@Component
class TranslationMetrics(private val registry: MeterRegistry) {
	fun recordMessageOutcome(outcome: String, target: TargetLanguage) {
		registry.counter("dt.translation.messages", "outcome", outcome, "target", target.code).increment()
	}

	fun recordReverseCache(target: TargetLanguage) {
		registry.counter("dt.translation.reverse.cache", "target", target.code).increment()
	}

	fun recordOpenAiUsage(prompt: Long, cached: Long, completion: Long, reasoning: Long, finishReason: String) {
		val safeCached = cached.coerceIn(0L, prompt.coerceAtLeast(0L))
		val uncachedPrompt = (prompt - safeCached).coerceAtLeast(0L)
		if (prompt > 0) registry.counter("dt.openai.tokens", "type", "prompt").increment(prompt.toDouble())
		if (safeCached > 0) registry.counter("dt.openai.tokens", "type", "cached").increment(safeCached.toDouble())
		if (uncachedPrompt > 0) registry.counter("dt.openai.tokens", "type", "uncached_prompt").increment(uncachedPrompt.toDouble())
		if (completion > 0) registry.counter("dt.openai.tokens", "type", "completion").increment(completion.toDouble())
		if (reasoning > 0) registry.counter("dt.openai.tokens", "type", "reasoning").increment(reasoning.toDouble())
		registry.counter("dt.openai.calls", "finish", finishReason).increment()
	}

	fun recordOpenAiError() {
		registry.counter("dt.openai.calls", "finish", "error").increment()
	}

	fun recordOpenAiDuration(durationNanos: Long) {
		Timer.builder("dt.openai.duration")
			.publishPercentileHistogram()
			.register(registry)
			.record(Duration.ofNanos(durationNanos.coerceAtLeast(0L)))
	}

	fun recordRateLimitRejection(reason: String) {
		registry.counter("dt.ratelimit.rejected", "reason", reason).increment()
	}

	fun bindRateLimiter(dailyUsedSupplier: () -> Number, dailyLimit: Int) {
		Gauge.builder("dt.ratelimit.daily.used", dailyUsedSupplier)
			.register(registry)
		Gauge.builder("dt.ratelimit.daily.limit") { dailyLimit }
			.register(registry)
	}

	fun bindTranslationCache(cache: Cache<*, *>) {
		CaffeineCacheMetrics.monitor(registry, cache, "dt_translation_cache")
	}
}
