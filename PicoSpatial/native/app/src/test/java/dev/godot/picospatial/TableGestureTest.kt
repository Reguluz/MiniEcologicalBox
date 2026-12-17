package dev.godot.picospatial

import dev.godot.picospatial.TableGesture.Contact
import kotlin.math.PI
import kotlin.math.cos
import kotlin.math.sin
import org.junit.Assert.assertEquals
import org.junit.Assert.assertFalse
import org.junit.Assert.assertNull
import org.junit.Assert.assertTrue
import org.junit.Test

class TableGestureTest {
    private val gesture = TableGesture()
    private val left = Contact(2, -0.10f, 0f, 0f)
    private val right = Contact(7, 0.10f, 0f, 0f)

    @Test fun tapPassesThroughWhileIntentionalDragClaimsOnlyItsOwnGesture() {
        assertNull(gesture.update(listOf(left), true))
        assertNull(gesture.update(listOf(left.copy(y = .002f))))
        assertFalse(gesture.consuming)
        assertNull(gesture.update(emptyList()))
        assertFalse(gesture.consuming)
        gesture.update(listOf(right), true)
        val drag = checkNotNull(gesture.update(listOf(right.copy(y = -.015f, z = .008f))))
        assertEquals(TableGesture.Delta(0f, -.015f, .008f, 1f, 0f), drag)
        assertTrue(gesture.consuming)
        gesture.update(emptyList())
        assertFalse(gesture.consuming)
    }

    @Test fun stageRaysRotateOnTheirActualPlaneAndDoNotChangeZoom() {
        val stage = TableGesture(verticalSurface = true)
        stage.update(listOf(left, right))
        val d = stage.update(listOf(left.copy(x = -.08f, y = -.06f), right.copy(x = .08f, y = .06f)))!!
        assertEquals(.643501f, d.yaw, .0001f)
        assertEquals(1f, d.scale, .0001f)
        assertEquals(0f, d.y)
        gesture.update(listOf(left, right))
        assertNull(gesture.update(listOf(left.copy(x = -.08f, y = -.06f), right.copy(x = .08f, y = .06f))))
    }

    @Test fun fixedMidpointPinchesAreIncrementalAndIndependentOfPointerOrder() {
        assertNull(gesture.update(listOf(left, right)))
        assertTrue(gesture.consuming)
        val spread = gesture.update(listOf(right.copy(x = .15f), left.copy(x = -.15f)))!!
        assertEquals(1.5f, spread.scale, .00001f)
        assertEquals(0f, spread.x, .00001f)
        assertEquals(0f, spread.yaw, .00001f)
        val pinch = gesture.update(listOf(left, right))!!
        assertEquals(1f, spread.scale * pinch.scale, .00001f)
        assertNull(gesture.update(listOf(right, left)))
    }

    @Test fun panRotateAndScaleAreIndependentAndYawUsesTheShortestArc() {
        fun pair(angle: Float, x: Float, y: Float, z: Float, span: Float) = listOf(
            left.copy(x = x - cos(angle) * span, y = y, z = z + sin(angle) * span),
            right.copy(x = x + cos(angle) * span, y = y, z = z - sin(angle) * span))
        gesture.update(pair(PI.toFloat() - .10f, 0f, 0f, 0f, .10f))
        val move = gesture.update(pair(-PI.toFloat() + .15f, .05f, -.04f, .02f, .12f))!!
        assertEquals(.05f, move.x, .00001f)
        assertEquals(-.04f, move.y, .00001f)
        assertEquals(.02f, move.z, .00001f)
        assertEquals(1.2f, move.scale, .00001f)
        assertEquals(.25f, move.yaw, .00001f)
    }

    @Test fun liftingOrReplacingAHandRebasesWithoutJumpingOrTapping() {
        gesture.update(listOf(left))
        assertNull(gesture.update(listOf(left, right)))
        assertNull(gesture.update(listOf(right)))
        assertTrue(gesture.consuming)
        assertNull(gesture.update(listOf(right.copy(x = .101f))))
        assertEquals(.02f, gesture.update(listOf(right.copy(x = .12f)))!!.x, .00001f)
        assertNull(gesture.update(listOf(left, right)))
        assertNull(gesture.update(listOf(left.copy(id = 20, y = .08f), right)))
        assertNull(gesture.update(listOf(right), newContact = true))
        assertFalse(gesture.consuming)
    }

    @Test fun ignoresCoincidentContactsTrackingLossAndDiscontinuities() {
        gesture.update(listOf(left, right))
        assertNull(gesture.update(listOf(left, right.copy(x = -.099f))))
        assertNull(gesture.update(listOf(left, right)))
        assertNull(gesture.update(listOf(left, right.copy(z = Float.NaN))))
        assertNull(gesture.update(listOf(left, right)))
        assertNull(gesture.update(listOf(left.copy(x = Float.POSITIVE_INFINITY))))
        assertNull(gesture.update(listOf(left)))
        assertNull(gesture.update(listOf(left.copy(x = 3f))))
        assertNull(gesture.update(listOf(left, right, right.copy(id = 3))))
        assertNull(gesture.update(listOf(left, right)))
        val pan = gesture.update(listOf(left.copy(x = -.06f), right.copy(x = .14f)))!!
        assertEquals(.04f, pan.x, .00001f)
    }

    @Test fun verticalGripsDoNotCreateUnstableYaw() {
        gesture.update(listOf(left, right.copy(x = left.x, y = .15f)))
        val up = gesture.update(listOf(left.copy(y = .02f), right.copy(x = left.x, y = .20f)))!!
        assertEquals(0f, up.yaw, .00001f)
        assertEquals(1.2f, up.scale, .00001f)
        assertEquals(.035f, up.y, .00001f)
    }

    @Test fun holdingBothHandsStillDoesNotTurnScaleOrDrift() {
        gesture.update(listOf(left, right))
        repeat(100) { i ->
            val jitter = if (i % 2 == 0) .001f else -.001f
            assertNull(gesture.update(listOf(
                left.copy(x = left.x - jitter, y = jitter, z = jitter),
                right.copy(x = right.x + jitter, y = jitter, z = -jitter))))
        }
    }

    @Test fun slowPanAccumulatesWhileUnevenHandJitterDoesNotScaleOrTurn() {
        gesture.update(listOf(left, right))
        var moved = 0f
        for (i in 1..100) {
            val x = i * .0002f
            val jitter = if (i % 2 == 0) .0009f else -.0009f
            val delta = gesture.update(listOf(
                left.copy(x = left.x + x + jitter, z = jitter),
                right.copy(x = right.x + x - jitter, z = -jitter))) ?: continue
            assertEquals(1f, delta.scale, 0f)
            assertEquals(0f, delta.yaw, 0f)
            moved += delta.x
        }
        assertEquals(.020f, moved, .00151f)
        val sweep = gesture.update(listOf(left.copy(x = 0f), right.copy(x = .2f)))!!
        assertEquals(.10f, moved + sweep.x, .00001f)
    }

    @Test fun finePinchAndTwistSurviveSubThresholdStepsAcrossTheAngleSeam() {
        fun pair(i: Int): List<Contact> {
            val angle = PI.toFloat() - .07f + i * .001f
            val radius = .10f + i * .0001f
            val x = cos(angle) * radius
            val z = -sin(angle) * radius
            return listOf(left.copy(x = -x, z = -z), right.copy(x = x, z = z))
        }
        gesture.update(pair(0))
        var zoom = 1f
        var rotation = 0f
        for (i in 1..200) {
            val delta = gesture.update(pair(i)) ?: continue
            assertEquals(0f, delta.x, 0f)
            assertEquals(0f, delta.z, 0f)
            assertTrue(delta.scale >= 1f && delta.yaw >= 0f)
            zoom *= delta.scale
            rotation += delta.yaw
        }
        assertEquals(1.2f, zoom, .013f)
        assertEquals(.2f, rotation, .013f)
    }

    @Test fun singleHandNoiseAfterAnIntentionalTurnDoesNotTiltOrPan() {
        gesture.update(listOf(left))
        val start = left.copy(x = 0f)
        assertEquals(.1f, gesture.update(listOf(start))!!.x, .00001f)
        for (i in 1..20) {
            val jitter = if (i % 2 == 0) .001f else -.001f
            assertNull(gesture.update(listOf(start.copy(x = jitter, y = jitter, z = jitter))))
        }
        var total = 0f
        for (i in 1..40) {
            val delta = gesture.update(listOf(start.copy(x = .00025f * i))) ?: continue
            total += delta.x
        }
        assertEquals(.010f, total, .00151f)
    }

    @Test fun nearVerticalLeverCannotMakeAnArbitraryTurn() {
        val top = right.copy(x = left.x + .040f, y = .32f)
        gesture.update(listOf(left, top))
        val delta = gesture.update(listOf(left, top.copy(x = left.x, z = .040f, y = .38f)))!!
        assertEquals(0f, delta.yaw, 0f)
        assertTrue(delta.scale > 1.1f)
        assertEquals(.03f, delta.y, .00001f)
    }

    @Test fun depthFallbackFastSpikesAndDelayedTrackingRebaseWithoutKickback() {
        val a = left.copy(z = .11f, uptimeMillis = 1000)
        val b = right.copy(z = .12f, uptimeMillis = 1000)
        gesture.update(listOf(a, b))
        assertNull(gesture.update(listOf(a.copy(z = 0f, uptimeMillis = 1016), b.copy(uptimeMillis = 1016))))
        assertNull(gesture.update(listOf(a.copy(uptimeMillis = 1032), b.copy(uptimeMillis = 1032))))
        assertNull(gesture.update(listOf(a.copy(x = -.20f, uptimeMillis = 1048), b.copy(uptimeMillis = 1048))))
        assertNull(gesture.update(listOf(a.copy(uptimeMillis = 1064), b.copy(uptimeMillis = 1064))))
        assertNull(gesture.update(listOf(a.copy(y = .08f, uptimeMillis = 1620), b.copy(y = .08f, uptimeMillis = 1620))))
        val pan = gesture.update(listOf(a.copy(y = .09f, uptimeMillis = 1636), b.copy(y = .09f, uptimeMillis = 1636)))!!
        assertEquals(.010f, pan.y, .00001f)
        assertEquals(1f, pan.scale, 0f)
        assertEquals(0f, pan.yaw, 0f)
    }
}
