package com.eoehd1ek.dt

import org.junit.jupiter.api.BeforeEach
import org.junit.jupiter.api.Test
import org.junit.jupiter.params.ParameterizedTest
import org.junit.jupiter.params.provider.ValueSource
import org.mockito.Mockito
import org.springframework.beans.factory.annotation.Autowired
import org.springframework.boot.test.context.SpringBootTest
import org.springframework.boot.webmvc.test.autoconfigure.AutoConfigureMockMvc
import org.springframework.boot.test.web.server.LocalManagementPort
import org.springframework.boot.test.web.server.LocalServerPort
import org.springframework.http.HttpHeaders
import org.springframework.http.MediaType
import org.springframework.test.context.bean.override.mockito.MockitoBean
import org.springframework.test.web.servlet.MockMvc
import org.springframework.test.web.servlet.post
import tools.jackson.databind.ObjectMapper
import java.net.URI
import java.net.http.HttpClient
import java.net.http.HttpRequest
import java.net.http.HttpResponse
import kotlin.test.assertEquals

@SpringBootTest(
	webEnvironment = SpringBootTest.WebEnvironment.RANDOM_PORT,
	properties = ["APP_TOKEN=test-token", "OPENAI_API_KEY=test-key", "OPENAI_MODEL=gpt-4o-mini", "management.server.port=0"],
)
@AutoConfigureMockMvc
class DtApplicationTests {
	@Autowired private lateinit var mvc: MockMvc
	@Autowired private lateinit var mapper: ObjectMapper
	@LocalServerPort private var serverPort: Int = 0
	@LocalManagementPort private var managementPort: Int = 0
	@MockitoBean private lateinit var model: TranslationModel
	private val calls = mutableListOf<List<Long>>()
	private var reply: (List<Long>) -> String = ::validReply

	@BeforeEach
	fun prepareModel() {
		Mockito.`when`(model.translate(Mockito.anyString(), Mockito.anyString())).thenAnswer { call ->
			val batch = mapper.readTree(call.getArgument<String>(1))
			val ids = batch.properties().map { it.key.toLong() }
			calls.add(ids)
			reply(ids)
		}
	}

	@Test
	fun `authentication precedes request validation and uses no model calls`() {
		post("not JSON", token = null).andExpect { status { isUnauthorized() } }
		post("not JSON", token = "wrong").andExpect { status { isUnauthorized() } }
		assertEquals(emptyList(), calls)
	}

	@Test
	fun `application port exposes only the public liveness path and does not call the model`() {
		HttpClient.newHttpClient().use { client ->
			fun get(port: Int, path: String) = client.send(
				HttpRequest.newBuilder(URI("http://127.0.0.1:$port$path")).GET().build(),
				HttpResponse.BodyHandlers.ofString(),
			)
			val health = get(serverPort, "/healthz")
			assertEquals(200, health.statusCode())
			assertEquals(mapper.readTree("""{"status":"UP"}"""), mapper.readTree(health.body()))
			assertEquals(404, get(serverPort, "/actuator/health").statusCode())
			assertEquals(404, get(serverPort, "/actuator/prometheus").statusCode())
			assertEquals(200, get(managementPort, "/actuator/prometheus").statusCode())
		}
		assertEquals(emptyList(), calls)
	}

	@Test
	fun `validates batch size each text total text and required fields`() {
		val valid = body(listOf(TranslationMessage(1, "hello")))
		val tooLong = "x".repeat(201)
		val invalidBodies = listOf(
			body(emptyList()),
			body(List(21) { TranslationMessage(it.toLong(), "hi") }),
			body(listOf(TranslationMessage(1, tooLong))),
			body(List(5) { TranslationMessage(it.toLong(), "x".repeat(200)) } + TranslationMessage(5, "x")),
			body(listOf(TranslationMessage(1, " "))),
			body(listOf(TranslationMessage(1, "a"), TranslationMessage(1, "b"))),
			valid.replace("\"id\":1,", ""),
			valid.replace("\"id\":1", "\"id\":null"),
			valid.replace("\"id\":1", "\"id\":1.5"),
			valid.replace("\"en\"", "\"auto\""),
			valid.replace("\"source\":\"auto\"", "\"source\":\"fr\""),
			valid.replace("\"OCR\"", "0"),
			valid.replace("{\"id\":1,\"text\":\"hello\"}", "null"),
		)
		invalidBodies.forEach { invalid -> post(invalid, peer = "192.0.2.2").andExpect { status { isBadRequest() } } }
		assertEquals(emptyList(), calls)
	}

	@Test
	fun `accepts exact text limits counted in Unicode code points`() {
		post(body(List(5) { TranslationMessage(it.toLong(), String(Character.toChars(0x20000 + it)).repeat(200)) }), peer = "192.0.2.3")
			.andExpect { status { isOk() } }
		assertEquals(listOf(listOf(0L, 1L, 2L, 3L, 4L)), calls)
	}

	@ParameterizedTest
	@ValueSource(strings = ["malformed", "missing", "no-id", "blank", "duplicate", "trailing", "unavailable"])
	fun `invalid upstream batches return 502 without caching any misses`(failure: String) {
		val first = TranslationMessage(1, "first $failure")
		val second = TranslationMessage(2, "second $failure")
		val batch = body(listOf(first, second))
		reply = {
			when (failure) {
				"malformed" -> """{"1":"valid","""
				"missing" -> """{"1":"valid"}"""
				"no-id" -> """{"1":"valid","abc":"unmatched"}"""
				"blank" -> """{"1":"valid","2":" "}"""
				"duplicate" -> """{"1":"valid","1":"repeated"}"""
				"trailing" -> validReply(it) + " []"
				else -> error("simulated upstream failure")
			}
		}
		post(batch).andExpect { status { isBadGateway() } }
		reply = ::validReply
		post(batch).andExpect {
			status { isOk() }
			jsonPath("\$.translations[0].text") { value("translation 1") }
			jsonPath("\$.translations[1].text") { value("translation 2") }
		}
		post(batch).andExpect { status { isOk() } }
		assertEquals(listOf(listOf(1L, 2L), listOf(1L, 2L)), calls)
	}

	@Test
	fun `auth failure does not consume quota and spoofed forwarded headers do not split peer quota`() {
		val request = body(listOf(TranslationMessage(1, "limit request")))
		val peer = "192.0.2.30"
		post(request, token = null, peer = peer).andExpect { status { isUnauthorized() } }
		repeat(30) { post(request, peer = peer).andExpect { status { isOk() } } }
		post(request, peer = peer, forwardedFor = "192.0.2.31").andExpect {
			status { isTooManyRequests() }
			header { exists(HttpHeaders.RETRY_AFTER) }
		}
		post(request, peer = "192.0.2.32").andExpect { status { isOk() } }
		assertEquals(listOf(listOf(1L)), calls)
	}

	private fun validReply(ids: List<Long>) = mapper.writeValueAsString(ids.associate { it.toString() to "translation $it" })

	private fun body(messages: List<TranslationMessage>) =
		mapper.writeValueAsString(TranslationRequest(TranslationMode.OCR, "auto", TargetLanguage.EN, messages))

	private fun post(json: String, token: String? = "test-token", peer: String = "192.0.2.1", forwardedFor: String? = null) =
		mvc.post(TranslationController.PATH) {
			contentType = MediaType.APPLICATION_JSON
			content = json
			with { request -> request.apply { remoteAddr = peer } }
			if (token != null) header("X-App-Token", token)
			if (forwardedFor != null) header("X-Forwarded-For", forwardedFor)
		}
}
