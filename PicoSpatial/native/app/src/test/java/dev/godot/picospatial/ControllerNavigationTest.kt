package dev.godot.picospatial

import org.junit.Assert.*
import org.junit.Test
import kotlin.math.sqrt

class ControllerNavigationTest {
    private val neutral = ControllerAxes()
    private val travel = ControllerAxes(right = 1f, forward = 1f, turn = 1f, zoom = 1f, lift = 1f)

    @Test fun movingViewerReversesTranslationWithoutReversingTurnOrZoom() {
        val table = travel.delta(0.02f)!!
        val view = table.forViewer()
        assertTrue(view.x < 0 && view.z > 0 && view.y < 0)
        assertEquals(table.yaw, view.yaw)
        assertEquals(table.scale, view.scale)
        val straight = ControllerAxes(forward = 1f).delta(0.02f)!!.forViewer()
        assertEquals(1.28f, straight.z / 0.02f, 0.0001f)
    }

    @Test fun neutralNoiseAndInvalidValuesCannotDriftTheView() {
        assertNull(neutral.delta(.01f))
        assertNull(ControllerAxes(.15f, -.14f, -.15f, .14f, -.04f).delta(.02f))
        assertNull(ControllerAxes(Float.NaN, Float.POSITIVE_INFINITY).delta(.02f))
        assertNull(travel.delta(Float.NaN))
        assertNull(travel.delta(-1f))
        val zoom = ControllerAxes(turn = .11f, zoom = .65f).delta(.02f)!!
        assertEquals(0f, zoom.yaw, 0f)
        assertTrue(zoom.scale > 1f)
    }

    @Test fun allAxesFollowTheSameSignConventionAndLimitDiagonalSpeed() {
        val d = travel.delta(.02f)!!
        assertTrue(d.x > 0f && d.y > 0f && d.z < 0f && d.scale > 1f && d.yaw > 0f)
        val single = ControllerAxes(right = 1f).delta(.02f)!!
        assertEquals(single.x, sqrt(d.x*d.x + d.y*d.y + d.z*d.z), .000001f)
        val reverse = ControllerAxes(-1f, -1f, -1f, -1f, -1f).delta(.02f)!!
        assertEquals(-d.yaw, reverse.yaw, 0f)
        assertEquals(-d.y, reverse.y, 0f)
        assertEquals(1f, d.scale * reverse.scale, .000001f)
    }

    @Test fun preciseSmallCorrectionsAndConsistentTravelAtDifferentFrameRates() {
        val fine = ControllerAxes(right = .35f).delta(.02f)!!
        val full = ControllerAxes(right = 1f).delta(.02f)!!
        assertTrue(fine.x > 0f && fine.x < .15f * full.x)
        val slow = travel.delta(1f / 45f)!!
        val fast = travel.delta(1f / 90f)!!
        assertEquals(slow.z, fast.z * 2, .000001f)
        assertEquals(slow.yaw, fast.yaw * 2, .000001f)
        assertEquals(slow.scale, fast.scale * fast.scale, .000001f)
        assertEquals(travel.delta(.04f), travel.delta(2f))
    }

    @Test fun tapsAreLatchedAcrossFramesWithoutRepeatingOrFiringAtEntry() {
        val input = ControllerSamples()
        input.offer(100, neutral, center = true, leave = true)
        assertNull(input.takeAction(101))
        input.offer(108, neutral, center = false, leave = false)
        input.offer(113, travel, center = true, leave = false)
        assertNull(input.movement(114, .01f))
        input.offer(115, neutral, center = false, leave = false)
        assertEquals(ControllerSamples.Action.CENTER, input.takeAction(116))
        assertNull(input.takeAction(117))
        input.offer(118, travel, center = true, leave = true)
        assertEquals(ControllerSamples.Action.LEAVE, input.takeAction(120))
        input.offer(126, travel, center = true, leave = true)
        assertNull(input.takeAction(130))
        assertNull(input.movement(132, .01f))
    }

    @Test fun trackingLossStopsMotionAndDropsPendingActionsUntilARealNewPress() {
        val input = ControllerSamples()
        input.offer(100, travel, center = false, leave = false)
        assertNotNull(input.movement(108, .01f))
        assertNull(input.movement(300, .01f))
        input.offer(330, travel, center = true, leave = false)
        assertNull(input.takeAction(332))
        input.offer(340, neutral, center = false, leave = false)
        input.offer(350, travel, center = true, leave = false)
        assertNull(input.takeAction(520))
        input.offer(540, neutral, center = false, leave = false)
        input.offer(550, neutral, center = true, leave = false)
        assertEquals(ControllerSamples.Action.CENTER, input.takeAction(558))
    }

    @Test fun aConcurrentPressIsPreservedAndOutOfOrderSamplesAreIgnored() {
        val input = ControllerSamples()
        input.offer(100, neutral, center = false, leave = false)
        input.offer(111, neutral, center = true, leave = false)
        input.offer(109, travel, center = false, leave = true)
        assertEquals(ControllerSamples.Action.CENTER, input.takeAction(110))
        assertNull(input.takeAction(120))
        assertNull(input.movement(120, .01f))
    }
}
