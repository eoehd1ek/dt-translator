package com.eoehd1ek.dt

import com.github.benmanes.caffeine.cache.Caffeine
import io.micrometer.core.instrument.simple.SimpleMeterRegistry
import org.springframework.beans.factory.annotation.Autowired
import org.springframework.stereotype.Component
import java.time.Clock
import java.time.Duration
import java.time.Instant
import java.time.LocalDate
import java.time.ZoneId

@Component
class TranslationRateLimiter @Autowired constructor(
	private val clock: Clock,
	private val metrics: TranslationMetrics,
) {
	constructor(clock: Clock) : this(clock, TranslationMetrics(SimpleMeterRegistry()))

	private val kst = ZoneId.of("Asia/Seoul")
	private val minute = Duration.ofMinutes(1)
	private val byIp = Caffeine.newBuilder().maximumSize(50_000).expireAfterAccess(minute).build<String, ArrayDeque<Instant>>()
	private var currentDay: LocalDate? = null
	private var acceptedToday = 0

	init {
		metrics.bindRateLimiter(::dailyUsed, DAILY_LIMIT)
	}

	@Synchronized
	fun dailyUsed(): Int {
		val today = clock.instant().atZone(kst).toLocalDate()
		return if (today == currentDay) acceptedToday else 0
	}

	/** Returns a Retry-After value in seconds, or null when admitted. */
	@Synchronized
	fun retryAfter(ip: String): Long? {
		val now = clock.instant()
		val today = now.atZone(kst).toLocalDate()
		if (today != currentDay) {
			currentDay = today
			acceptedToday = 0
		}
		if (acceptedToday >= DAILY_LIMIT) {
			metrics.recordRateLimitRejection("daily")
			return secondsUntil(now, today.plusDays(1).atStartOfDay(kst).toInstant())
		}

		val requests = byIp.get(ip) { ArrayDeque() }
		val cutoff = now.minus(minute)
		while (requests.firstOrNull()?.let { it <= cutoff } == true) requests.removeFirst()
		if (requests.size >= PER_IP_PER_MINUTE_LIMIT) {
			metrics.recordRateLimitRejection("ip")
			return secondsUntil(now, requests.first().plus(minute))
		}

		requests.addLast(now)
		acceptedToday++
		return null
	}

	private fun secondsUntil(now: Instant, end: Instant): Long {
		val wait = Duration.between(now, end)
		return (wait.seconds + if (wait.nano == 0) 0 else 1).coerceAtLeast(1)
	}

	private companion object {
		const val DAILY_LIMIT = 30_000
		const val PER_IP_PER_MINUTE_LIMIT = 30
	}
}
