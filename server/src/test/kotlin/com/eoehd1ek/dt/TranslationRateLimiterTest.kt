package com.eoehd1ek.dt

import org.junit.jupiter.api.Test
import org.springframework.mock.web.MockHttpServletRequest
import java.time.Clock
import java.time.Instant
import java.time.ZoneId
import java.time.ZoneOffset
import java.util.concurrent.Executors
import kotlin.test.assertEquals
import kotlin.test.assertNull

class TranslationRateLimiterTest {
	@Test
	fun `each IP gets 30 requests in a rolling minute under concurrency`() {
		val clock = MutableClock(Instant.parse("2026-12-23T00:00:59Z"))
		val limiter = TranslationRateLimiter(clock)
		val results = Executors.newFixedThreadPool(8).use { executor ->
			(1..40).map { executor.submit<Long?> { limiter.retryAfter("client-a") } }.map { it.get() }
		}
		assertEquals(30, results.count { it == null })
		assertEquals(10, results.count { it == 60L })
		assertNull(limiter.retryAfter("client-b"))
		clock.now = clock.now.plusSeconds(59).plusMillis(999)
		assertEquals(1L, limiter.retryAfter("client-a"))
		clock.now = clock.now.plusMillis(1)
		assertNull(limiter.retryAfter("client-a"))
	}

	@Test
	fun `global quota admits 200000 and resets at KST midnight without resetting IP quota`() {
		val clock = MutableClock(Instant.parse("2026-12-23T14:59:30Z"))
		val limiter = TranslationRateLimiter(clock)
		repeat(200_000) { assertNull(limiter.retryAfter("client-${it / 30}")) }
		assertEquals(30L, limiter.retryAfter("new-client"))
		clock.now = clock.now.plusSeconds(30)
		assertNull(limiter.retryAfter("new-client"))
		assertEquals(30L, limiter.retryAfter("client-0"))
	}

	@Test
	fun `uses the first untrusted hop from the right only when socket peer is trusted`() {
		val limiter = TranslationRateLimiter(Clock.systemUTC())
		val protection = TranslationProtection("test-token", "10.0.0.1,10.0.0.2", limiter)
		val request = MockHttpServletRequest().apply {
			remoteAddr = "192.0.2.2"
			addHeader("X-Forwarded-For", "192.0.2.99, 192.0.2.3, 10.0.0.2")
		}
		assertEquals("192.0.2.2", protection.clientIp(request))
		request.remoteAddr = "10.0.0.1"
		assertEquals("192.0.2.3", protection.clientIp(request))
		request.removeHeader("X-Forwarded-For")
		request.addHeader("X-Forwarded-For", "invalid.example")
		assertEquals("10.0.0.1", protection.clientIp(request))
	}

	private class MutableClock(var now: Instant) : Clock() {
		override fun getZone(): ZoneId = ZoneOffset.UTC
		override fun withZone(zone: ZoneId): Clock = fixed(now, zone)
		override fun instant(): Instant = now
	}
}
