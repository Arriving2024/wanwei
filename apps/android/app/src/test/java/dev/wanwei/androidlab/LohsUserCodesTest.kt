package dev.wanwei.androidlab

import org.junit.Assert.*
import org.junit.Test
import java.time.Instant
import java.util.Base64

class LohsUserCodesTest {
    private val now = Instant.parse("2026-10-20T00:00:00Z")
    private val id = "1819f151-40e7-44b4-81a5-ae9e5f1ac926"
    private val challenge = "1".repeat(32)
    private val phone = "a".repeat(64)
    private val windows = "b".repeat(64)
    private fun join(expiry: Instant = now.plusSeconds(300)) = LohsUserCodes.Join(id, challenge, expiry.toString(), "万维_5G", "password123", 1, phone)
    private fun confirmation(fields: String = ""): String = token("WWC1.", """{"schema":"wanwei.lohs.confirm/1","sessionId":"$id","challenge":"$challenge","phonePin":"$phone","windowsPin":"$windows","localAddress":"192.168.49.2","remoteAddress":"192.168.49.1","prefixLength":24,"expiresAtUtc":"${now.plusSeconds(300)}"$fields}""")
    private fun token(prefix: String, raw: String) = prefix + Base64.getUrlEncoder().withoutPadding().encodeToString(raw.toByteArray(Charsets.UTF_8))
    private fun raw(code: String) = String(Base64.getUrlDecoder().decode(code.substring(5)),Charsets.UTF_8)
    private fun invalid(action: () -> Unit) { try { action(); fail("Accepted invalid connection code") } catch (expected: LohsUserCodes.InvalidCode) { assertEquals("INVALID_CONNECTION_CODE",expected.message) } }

    @Test fun unicodeJoinRoundTripsWithoutPaddingAndBindsPasswordOnlyInMemoryValue() {
        val original = join()
        val encoded = LohsUserCodes.encodeJoin(original,now)
        assertTrue(encoded.startsWith("WWJ1.")); assertFalse(encoded.contains('='))
        val decoded = LohsUserCodes.parseJoin(encoded,now)
        assertEquals(original.ssid,decoded.ssid); assertEquals(original.passphrase,decoded.passphrase)
        assertFalse(decoded.toString().contains(original.passphrase))
    }
    @Test fun confirmationBindsEverySessionIdentityAndExpiryField() {
        val code = confirmation()
        assertEquals(windows,LohsUserCodes.parseConfirmation(code,join(),now).windowsPin)
        listOf(id to "2819f151-40e7-44b4-81a5-ae9e5f1ac926", challenge to "2".repeat(32), phone to "c".repeat(64),
            now.plusSeconds(300).toString() to now.plusSeconds(299).toString()).forEach { (before,after) ->
            invalid { LohsUserCodes.parseConfirmation(token("WWC1.",raw(code).replace(before,after)),join(),now) }
        }
    }
    @Test fun fingerprintsMustBeFullLowercaseHexAndRoleCannotBeCoerced() {
        listOf("b".repeat(63), "B".repeat(64), "g".repeat(64)).forEach { pin ->
            invalid { LohsUserCodes.parseConfirmation(token("WWC1.",raw(confirmation()).replace(windows,pin)),join(),now) }
        }
        invalid { LohsUserCodes.parseJoin(token("WWJ1.",raw(LohsUserCodes.encodeJoin(join(),now)).replace("\"securityType\":1","\"securityType\":\"1\"")),now) }
    }
    @Test fun duplicateFieldsIncludingEscapedAliasesAndUnknownKeysAreRejected() {
        invalid { LohsUserCodes.parseConfirmation(confirmation(",\"prefixLength\":24"),join(),now) }
        invalid { LohsUserCodes.parseConfirmation(confirmation(",\"prefix\\u004cength\":24"),join(),now) }
        invalid { LohsUserCodes.parseConfirmation(confirmation(",\"extra\":1"),join(),now) }
    }
    @Test fun exactPrivateIpv4PrefixAndDifferentHostAreRequired() {
        val code = raw(confirmation())
        listOf("192.168.49.2" to "192.168.50.2", "192.168.49.2" to "192.168.49.1", "192.168.49.2" to "192.168.49.255",
            "192.168.49.2" to "192.168.049.2", "192.168.49.1" to "example.com", "\"prefixLength\":24" to "\"prefixLength\":31").forEach { (before,after) ->
            invalid { LohsUserCodes.parseConfirmation(token("WWC1.",code.replace(before,after)),join(),now) }
        }
    }
    @Test fun boundedExpiryRejectsOldOrUnboundedCodesWithoutExtendingOwnerDeadline() {
        invalid { LohsUserCodes.encodeJoin(join(now.minusSeconds(31)),now) }
        invalid { LohsUserCodes.encodeJoin(join(now.plusSeconds(301)),now) }
        assertNotNull(LohsUserCodes.parseConfirmation(confirmation(),join(),now.plusSeconds(320)))
        invalid { LohsUserCodes.parseConfirmation(confirmation(),join(),now.plusSeconds(331)) }
        val life = LocalHotspotSafety.Lifecycle(1,100,LocalHotspotSafety.USER_ACTIVE_MS)
        life.started(1,200,true)
        assertEquals(300_200L,life.activeDeadline)
        life.started(1,10_000,true)
        assertEquals(300_200L,life.activeDeadline)
        assertTrue(life.activeExpired(300_200))
    }
    @Test fun paddedOversizedWrongPrefixMalformedUtf8AndNonJsonFormsAreRejected() {
        val code = confirmation()
        invalid { LohsUserCodes.parseConfirmation("$code=",join(),now) }
        invalid { LohsUserCodes.parseConfirmation("WWC1."+"a".repeat(4096),join(),now) }
        invalid { LohsUserCodes.parseConfirmation(code.replace("WWC1.","WWJ1."),join(),now) }
        invalid { LohsUserCodes.parseConfirmation("WWC1."+Base64.getUrlEncoder().withoutPadding().encodeToString(byteArrayOf(0xc3.toByte(),0x28)),join(),now) }
        listOf(raw(code)+"false",raw(code).replace("24","024"),raw(code).replace("24","24.0"),raw(code).replace("24","true"),raw(code).replace("24","[24]"),raw(code).replace("24","{\"a\":24}"),raw(code).replace("{","{/*comment*/")).forEach {
            invalid { LohsUserCodes.parseConfirmation(token("WWC1.",it),join(),now) }
        }
    }
    @Test fun unsecuredOrUnsupportedApCannotProduceUserJoinCode() {
        listOf(0,3,4).forEach { security -> invalid { LohsUserCodes.encodeJoin(LohsUserCodes.Join(id,challenge,now.plusSeconds(300).toString(),"test","password123",security,phone),now) } }
    }
    @Test fun sessionIdsAreCanonicalLowercaseNonemptyUuids() {
        listOf("00000000-0000-0000-0000-000000000000",id.uppercase(),"1-1-1-1-1").forEach { session ->
            invalid { LohsUserCodes.encodeJoin(LohsUserCodes.Join(session,challenge,now.plusSeconds(300).toString(),"test","password123",1,phone),now) }
        }
    }
    @Test fun userPathCannotBeBorrowedForDebugFixtureOrOperatorPreauthorization() {
        assertTrue(LocalHotspotSafety.userTransferModeAllowed(true,false,false,false,true))
        assertFalse(LocalHotspotSafety.userTransferModeAllowed(true,true,false,false,true))
        assertFalse(LocalHotspotSafety.userTransferModeAllowed(true,false,true,false,true))
        assertFalse(LocalHotspotSafety.userTransferModeAllowed(true,false,false,true,true))
        assertFalse(LocalHotspotSafety.userTransferModeAllowed(true,false,false,false,false))
        assertFalse(LocalHotspotSafety.userTransferModeAllowed(false,true,true,false,true))
    }
}
