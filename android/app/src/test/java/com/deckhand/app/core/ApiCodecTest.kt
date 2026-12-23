package com.deckhand.app.core

import org.json.JSONObject
import org.junit.Assert.assertEquals
import org.junit.Assert.assertFalse
import org.junit.Assert.assertNotNull
import org.junit.Assert.assertNull
import org.junit.Assert.assertTrue
import org.junit.Test

class ApiCodecTest {
    private val token = "A".repeat(43)

    @Test
    fun encodesPairRequestJson() {
        val encoded = ApiCodec.encodePairRequest("ABCDEFGH", "Moto G")
        val json = JSONObject(encoded)
        assertEquals("ABCDEFGH", json.getString("code"))
        assertEquals("Moto G", json.getString("deviceName"))
    }

    @Test
    fun parsesPairResponseAndRejectsUnsafeTokens() {
        val valid = ApiCodec.parsePairResponse("""{"token":"$token","deviceId":"d1","deviceName":"Moto G"}""")
        assertEquals(PairResult(token, "d1", "Moto G"), valid)

        assertNull(ApiCodec.parsePairResponse("""{"token":"short","deviceId":"d1","deviceName":"Moto G"}"""))
        assertNull(ApiCodec.parsePairResponse("""{"token":"$token\r\nX-Evil: 1","deviceId":"d1","deviceName":"Moto G"}"""))
        assertNull(ApiCodec.parsePairResponse("""{"deviceId":"d1","deviceName":"Moto G"}"""))
        assertNull(ApiCodec.parsePairResponse("""{"token":"$token","deviceName":"Moto G"}"""))
        assertNull(ApiCodec.parsePairResponse("not json"))
    }

    @Test
    fun parsesAppsListWithPoliciesAndExtraFields() {
        val body = """
            {"apps":[
              {"id":"claude","name":"Claude","running":true,"closeBehavior":"minimizeToTray","forceCloseAllowed":true,"extra":"ignored"},
              {"id":"obs","name":"OBS Studio","running":false,"closeBehavior":"gracefulOnly","forceCloseAllowed":false}
            ]}
        """.trimIndent()
        val apps = ApiCodec.parseApps(body)
        assertNotNull(apps)
        assertEquals(2, apps!!.size)
        assertEquals(AppItem("claude", "Claude", true, "minimizeToTray", true), apps[0])
        assertEquals(AppItem("obs", "OBS Studio", false, "gracefulOnly", false), apps[1])
        assertFalse(apps[1].forceCloseAllowed)
    }

    @Test
    fun parseAppsAcceptsEmptyList() {
        assertEquals(emptyList<AppItem>(), ApiCodec.parseApps("""{"apps":[]}"""))
    }

    @Test
    fun parseAppsRejectsMalformedOrDuplicateEntries() {
        assertNull(ApiCodec.parseApps(""))
        assertNull(ApiCodec.parseApps("[]"))
        assertNull(ApiCodec.parseApps("""{"apps":{}}"""))
        assertNull(ApiCodec.parseApps("""{"apps":[{"id":"claude","name":"Claude","running":"yes","closeBehavior":"gracefulOnly","forceCloseAllowed":false}]}"""))
        assertNull(ApiCodec.parseApps("""{"apps":[{"id":"claude","name":"Claude","running":true,"closeBehavior":"gracefulOnly"}]}"""))
        assertNull(ApiCodec.parseApps("""{"apps":[{"id":"","name":"Claude","running":true,"closeBehavior":"gracefulOnly","forceCloseAllowed":false}]}"""))
        assertNull(ApiCodec.parseApps("""{"apps":[
            {"id":"claude","name":"Claude","running":true,"closeBehavior":"gracefulOnly","forceCloseAllowed":false},
            {"id":"claude","name":"Claude 2","running":false,"closeBehavior":"gracefulOnly","forceCloseAllowed":false}
        ]}"""))
    }

    @Test
    fun parsesActionResponsesWithActionSpecificOutcomes() {
        assertEquals(
            ActionResult("claude", true, "started"),
            ApiCodec.parseActionResult("""{"id":"claude","running":true,"outcome":"started"}""", "claude", AppAction.LAUNCH),
        )
        assertEquals(
            ActionResult("claude", true, "broughtToFront"),
            ApiCodec.parseActionResult("""{"id":"claude","running":true,"outcome":"broughtToFront"}""", "claude", AppAction.LAUNCH),
        )
        assertEquals(
            ActionResult("discord", true, "runningInTray"),
            ApiCodec.parseActionResult("""{"id":"discord","running":true,"outcome":"runningInTray"}""", "discord", AppAction.CLOSE),
        )
        assertEquals(
            ActionResult("obs", false, "closed"),
            ApiCodec.parseActionResult("""{"id":"obs","running":false,"outcome":"closed"}""", "obs", AppAction.CLOSE),
        )
        assertEquals(
            ActionResult("claude", false, "forceClosed"),
            ApiCodec.parseActionResult("""{"id":"claude","running":false,"outcome":"forceClosed"}""", "claude", AppAction.FORCE_CLOSE),
        )
        assertNull(ApiCodec.parseActionResult("""{"id":"claude","running":true,"outcome":"forceClosed"}""", "claude", AppAction.LAUNCH))
        assertNull(ApiCodec.parseActionResult("""{"id":"other","running":true,"outcome":"started"}""", "claude", AppAction.LAUNCH))
        assertNull(ApiCodec.parseActionResult("""{"id":"claude","outcome":"started"}""", "claude", AppAction.LAUNCH))
        assertNull(ApiCodec.parseActionResult("""{"id":"claude","running":true,"outcome":"closed"}""", "claude", AppAction.LAUNCH))
        assertNull(ApiCodec.parseActionResult("""{"id":"claude","running":true,"outcome":"closed"}""", "claude", AppAction.CLOSE))
        assertNull(ApiCodec.parseActionResult("""{"id":"claude","running":false,"outcome":"started"}""", "claude", AppAction.LAUNCH))
        assertNull(ApiCodec.parseActionResult("""{"id":"claude","running":true,"outcome":"forceClosed"}""", "claude", AppAction.FORCE_CLOSE))
        assertNull(ApiCodec.parseActionResult("not json", "claude", AppAction.LAUNCH))
    }

    @Test
    fun parsesErrorBodiesLeniently() {
        assertEquals(ApiErrorBody("rate_limited", "Too many", 12), ApiCodec.parseError("""{"error":"rate_limited","message":"Too many","retryAfterSeconds":12}"""))
        assertEquals(ApiErrorBody(null, null, null), ApiCodec.parseError("{}"))
        assertEquals(ApiErrorBody("invalid_code", null, null), ApiCodec.parseError("""{"error":"invalid_code","message":5}"""))
        assertNull(ApiCodec.parseError("not json"))
    }

    @Test
    fun buildsEncodedActionPaths() {
        assertEquals("/api/apps/claude/launch", ApiCodec.actionPath("claude", AppAction.LAUNCH))
        assertEquals("/api/apps/obs/close", ApiCodec.actionPath("obs", AppAction.CLOSE))
        assertEquals("/api/apps/a%2Fb%20c/force-close", ApiCodec.actionPath("a/b c", AppAction.FORCE_CLOSE))
        assertTrue(ApiCodec.pathSegment("safe-id_1.0~").matches(Regex("[A-Za-z0-9._~-]+")))
    }

    @Test
    fun appsCarryKindAndIconAndActionsNeverRun() {
        val app = ApiCodec.parseApps(
            """{"apps":[{"id":"videos","name":"Videos","running":false,"closeBehavior":"gracefulExit",
                "forceCloseAllowed":false,"kind":"action","iconVersion":"abc"}]}""",
        )!!.single()
        assertTrue(app.launchOnly)
        assertEquals("abc", app.iconVersion)

        val launched = """{"id":"videos","running":false,"outcome":"started"}"""
        assertNotNull(ApiCodec.parseActionResult(launched, "videos", AppAction.LAUNCH, launchOnly = true))
        assertNull(ApiCodec.parseActionResult(launched, "videos", AppAction.LAUNCH))
    }
}
