package com.eoehd1ek.dt

import jakarta.servlet.http.HttpServletRequest
import jakarta.servlet.http.HttpServletResponse
import org.springframework.beans.factory.annotation.Value
import org.springframework.context.annotation.Bean
import org.springframework.context.annotation.Configuration
import org.springframework.http.HttpHeaders
import org.springframework.http.HttpStatus
import org.springframework.stereotype.Component
import org.springframework.web.servlet.HandlerInterceptor
import org.springframework.web.servlet.config.annotation.InterceptorRegistry
import org.springframework.web.servlet.config.annotation.WebMvcConfigurer
import java.net.InetAddress
import java.security.MessageDigest
import java.time.Clock

@Component
class TranslationProtection(
	@Value("\${translation.app-token}") appToken: String,
	@Value("\${translation.trusted-proxy-ips:}") trustedProxyIps: String,
	private val limiter: TranslationRateLimiter,
) : HandlerInterceptor {
	private val expectedToken = appToken.also { require(it.isNotBlank()) { "APP_TOKEN must not be blank" } }.toByteArray()
	private val trustedProxies = trustedProxyIps.split(',').map(String::trim).filter(String::isNotEmpty)
		.map { requireNotNull(ipLiteral(it)) { "TRUSTED_PROXY_IPS must contain only literal IP addresses" } }.toSet()

	override fun preHandle(request: HttpServletRequest, response: HttpServletResponse, handler: Any): Boolean {
		if (request.method != "POST") return true
		val tokens = request.getHeaders("X-App-Token")
		if (!tokens.hasMoreElements() || !MessageDigest.isEqual(expectedToken, tokens.nextElement().toByteArray()) ||
			tokens.hasMoreElements()) {
			response.status = HttpServletResponse.SC_UNAUTHORIZED
			return false
		}
		val retryAfter = limiter.retryAfter(clientIp(request)) ?: return true
		response.status = HttpStatus.TOO_MANY_REQUESTS.value()
		response.setHeader(HttpHeaders.RETRY_AFTER, retryAfter.toString())
		return false
	}

	internal fun clientIp(request: HttpServletRequest): String {
		val peer = ipLiteral(request.remoteAddr) ?: return request.remoteAddr
		if (peer !in trustedProxies) return peer
		val chain = request.getHeaders("X-Forwarded-For").toList().flatMap { it.split(',') }
		// Walk from the socket peer toward the client, stopping at the first untrusted hop.
		for (hop in chain.asReversed()) {
			val address = ipLiteral(hop.trim()) ?: return peer
			if (address !in trustedProxies) return address
		}
		return peer
	}

	private fun ipLiteral(value: String): String? {
		if ('%' in value) return null // IPv6 zone identifiers are not part of a client IP.
		return try {
			InetAddress.ofLiteral(value).hostAddress
		} catch (_: IllegalArgumentException) {
			null
		}
	}
}

@Configuration
class TranslationWebConfiguration(private val protection: TranslationProtection) : WebMvcConfigurer {
	override fun addInterceptors(registry: InterceptorRegistry) {
		registry.addInterceptor(protection).addPathPatterns(TranslationController.PATH)
	}
}

@Configuration
class TranslationClockConfiguration {
	@Bean
	fun translationClock(): Clock = Clock.systemUTC()
}
