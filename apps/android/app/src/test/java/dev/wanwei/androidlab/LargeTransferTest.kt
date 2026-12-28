package dev.wanwei.androidlab

import org.junit.Assert.*
import org.junit.Test

class LargeTransferTest {
    @Test fun fileLimitsAreStorageBased() {
        val big = 4_294_967_369L
        assertTrue(PocketRules.fits(big, big + PocketRules.RESERVE))
        assertFalse(PocketRules.fits(big, big + PocketRules.RESERVE - 1))
        assertFalse(PocketRules.fits(-1,Long.MAX_VALUE))
        assertFalse(PocketRules.fits(Long.MAX_VALUE,Long.MAX_VALUE))
        assertTrue(PocketRules.fits(0,PocketRules.RESERVE))
        assertFalse(PocketRules.fits(0,0))
    }
    @Test fun acceptedTrafficExtendsBeyondFiveMinutes() {
        val window = TransferWindow(100)
        assertFalse(window.accept(99))
        assertTrue(window.accept(295100))
        assertFalse(window.accept(295101))
        repeat(40) {window.progress(300100+it*60000L,(it+1)*134_217_728L)}
        assertTrue(window.deadline>2600100)
        assertEquals(5L*1024*1024*1024,window.bytes)
        assertTrue(window.rate(2700000)>0)
    }
    @Test fun staleProgressCannotReactivateSession() {
        val a=TransferWindow(11)
        assertFalse(a.accept(a.deadline))
        a.progress(15,10)
        assertEquals(11L+300_000,a.deadline)
        val b=TransferWindow(0)
        assertTrue(b.accept(1))
        b.progress(2, 1)
        val first=b.deadline
        b.progress(40000,1)
        b.progress(41000,0)
        b.progress(first,2)
        assertEquals(first,b.deadline)
        assertEquals(1,b.bytes)
    }
    @Test fun attachmentKeepsUnicodeWithoutHeaderInjection() {
        val s=PocketRules.disposition("测试\r\nX:evil.txt")
        assertFalse(s.contains('\r'))
        assertFalse(s.contains('\n'))
        assertTrue(s.endsWith("%E6%B5%8B%E8%AF%95__X_evil.txt"))
    }
}
