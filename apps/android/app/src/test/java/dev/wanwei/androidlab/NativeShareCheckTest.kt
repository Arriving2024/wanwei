package dev.wanwei.androidlab

import org.junit.Assert.*
import org.junit.Test

class NativeShareCheckTest {
    @Test fun sampleUniqueBoundedAndVisible(){
        val a=NativeShareCheck.new()
        val b=NativeShareCheck.new()
        val num=Regex("核对码   ([0-9]{6})").find(a.bytes.toString(Charsets.UTF_8))!!.groupValues[1]
        assertTrue(a.codeMatches(num))
        assertFalse(a.codeMatches(num+"0"))
        assertTrue(a.bytes.size in 10..2048)
        assertTrue(a.label.matches(Regex("Wanwei-[0-9a-f]{8}\\.txt")))
        assertNotEquals(a.id,b.id)
        assertNotEquals(a.hash,b.hash)
        assertTrue(a.sameBytes(a.bytes.copyOf()))
        assertFalse(a.sameBytes(a.bytes+0))
        assertFalse(a.sameBytes(b.bytes))
    }
    @Test fun networkClaimsAreBounded(){
        assertTrue(NativeShareCheck.networkSummary(0,true,false,false).contains("未观察"))
        assertTrue(NativeShareCheck.networkSummary(1,false,false,false).contains("未知"))
        assertTrue(NativeShareCheck.networkSummary(1,true,true,false).contains("断开事件"))
        assertTrue(NativeShareCheck.networkSummary(1,true,false,true).contains("接入点变化"))
        assertTrue(NativeShareCheck.networkSummary(1,true,false,false).contains("未收到"))
    }
}
