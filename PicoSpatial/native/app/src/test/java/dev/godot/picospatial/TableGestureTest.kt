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
}
