package dev.godot.picospatial

import dev.godot.picospatial.TableGesture.Contact
import dev.godot.picospatial.SpatialPointerRouter.Pointer
import org.junit.Assert.*
import org.junit.Test

class SpatialPointerRouterTest {
    private val clicks = mutableListOf<String>()
    private val drags = mutableListOf<Pair<String, TableGesture.Delta>>()
    private val transforms = mutableListOf<TableGesture.Delta>()
    private val hidden = mutableSetOf<String>()
    private val feedback = mutableListOf<Pair<String, Boolean>>()
    private val router = SpatialPointerRouter(
        { it !in hidden }, clicks::add, { id, d -> drags.add(id to d) }, transforms::add,
        { id, down -> feedback.add(id to down) })
    private val button = SpatialInputs.Owners("Controls/Shuffle", null)
    private val tray = SpatialInputs.Owners(TableGesture.TARGET, TableGesture.TARGET)
    private val slider = SpatialInputs.Owners(null, "Latitude/Track")
    private fun touch(x: Float, owner: SpatialInputs.Owners? = null, id: Long = 1, up: Boolean = false) =
        Pointer(Contact(id, x, 0f, 0f), owner != null, up, !up, owner)

    @Test fun releaseDoesNotNeedASecondMatchingHit() {
        assertTrue(router.update(listOf(touch(.1f, button))))
        assertEquals(listOf(button.tap to true), feedback)
        router.update(listOf(touch(.104f)))
        router.update(listOf(touch(.105f, up = true)))
        assertFalse(router.update(listOf(touch(.105f, up = true))))
        assertEquals(listOf(button.tap), clicks)
        assertEquals(listOf(button.tap to true, button.tap to false), feedback)
        assertTrue(drags.isEmpty())
    }

    @Test fun duplicateHandDoesNotReleaseOrActivateTheSameButtonTwice() {
        router.update(listOf(touch(.1f, button), touch(.1f, button, id = 2)))
        router.update(listOf(touch(.1f), touch(.1f, id = 2, up = true)))
        assertEquals(listOf(button.tap to true), feedback)
        assertTrue(clicks.isEmpty())
        router.update(listOf(touch(.1f, up = true)))
        assertEquals(listOf(button.tap to true, button.tap to false), feedback)
        assertEquals(listOf(button.tap), clicks)
    }

    @Test fun dragOutLossOfFocusAndMissingPointersReleaseWithoutTapping() {
        router.update(listOf(touch(.1f, button)))
        router.update(listOf(touch(.15f)))
        assertEquals(false, feedback.last().second)
        router.update(listOf(touch(.1f, up = true)))
        router.update(listOf(touch(.1f, button)))
        router.cancel()
        router.update(listOf(touch(.1f, up = true)))
        router.update(listOf(touch(.1f, button)))
        router.update(emptyList())
        router.update(listOf(touch(.1f, up = true)))
        assertEquals(listOf(true, false, true, false, true, false), feedback.map { it.second })
        assertTrue(clicks.isEmpty())
    }

    @Test fun temporarilyDisabledButtonCannotCompleteAStaleTap() {
        router.update(listOf(touch(.1f, button)))
        hidden.add(button.tap!!)
        router.cancelHidden()
        assertEquals(false, feedback.last().second)
        assertFalse(router.update(listOf(touch(.1f, button, id = 2))))
        hidden.clear()
        router.update(listOf(touch(.1f, up = true), touch(.1f, id = 2, up = true)))
        assertEquals(2, feedback.size)
        assertTrue(clicks.isEmpty())
    }

    @Test fun gripStaysDepressedForTheWholeDragAndDoesNotClick() {
        val grip = SpatialInputs.Owners(null, "Dock/Handle")
        router.update(listOf(touch(.1f, grip)))
        router.update(listOf(touch(.16f)))
        assertEquals(listOf(grip.drag to true), feedback)
        assertEquals("Dock/Handle", drags.single().first)
        router.update(listOf(touch(.16f, up = true)))
        assertEquals(listOf(grip.drag to true, grip.drag to false), feedback)
        assertTrue(clicks.isEmpty())
    }

    @Test fun missingTargetHiddenControlAndCancelledPressNeverActivate() {
        assertFalse(router.update(listOf(touch(0f, SpatialInputs.Owners(null, null)))))
        router.update(listOf(touch(.1f, button)))
        router.update(emptyList())
        router.update(listOf(touch(.1f, up = true)))
        router.update(listOf(touch(.1f, button)))
        hidden.add(button.tap!!)
        router.update(listOf(touch(.1f, up = true)))
        hidden.clear()
        router.update(listOf(touch(.1f, button)))
        router.update(listOf(touch(.25f)))
        router.update(listOf(touch(.1f, up = true)))
        assertTrue(clicks.isEmpty())
    }

    @Test fun missingReleaseCoordinatesStillCompleteTheCapturedTap() {
        router.update(listOf(touch(.1f, button)))
        router.update(listOf(touch(Float.NaN, up = true)))
        assertEquals(listOf(button.tap), clicks)
        router.update(listOf(touch(.1f, button)))
        router.update(listOf(touch(Float.NaN)))
        router.update(listOf(touch(.1f, up = true)))
        assertEquals(1, clicks.size)
    }

    @Test fun sliderRemainsSeparateFromMovingTray() {
        router.update(listOf(touch(.1f, slider), touch(.2f, tray, 2)))
        router.update(listOf(touch(.12f), touch(.25f, id = 2)))
        router.update(listOf(touch(.12f, up = true), touch(.25f, id = 2, up = true)))
        assertEquals(listOf(slider.drag, tray.drag), drags.map { it.first })
        assertEquals(.02f, drags[0].second.x, .0001f)
        assertTrue(clicks.isEmpty() && transforms.isEmpty())
        assertTrue(feedback.isEmpty())
    }

    @Test fun pinchCanChangeHandsAndNeverReopensTheHiddenInterface() {
        router.update(listOf(touch(-.1f, tray)))
        router.update(listOf(touch(-.1f), touch(.1f, tray, 2)))
        router.update(listOf(touch(.15f, id = 2), touch(-.15f)))
        router.update(listOf(touch(.15f, id = 2, up = true), touch(-.15f)))
        router.update(listOf(touch(-.15f, up = true)))
        assertTrue(clicks.isEmpty() && drags.isEmpty())
        assertEquals(1.5f, transforms.single().scale, .0001f)
        router.update(listOf(touch(.0f, tray)))
        router.update(listOf(touch(.0f, up = true)))
        assertEquals(listOf(tray.tap), clicks)
    }

    @Test fun aSwipeWithNoIntermediateEventDoesNotActivateTheButtonOrTray() {
        router.update(listOf(touch(.1f, button)))
        router.update(listOf(touch(.15f, up = true)))
        router.update(listOf(touch(.1f, tray)))
        router.update(listOf(touch(.12f, up = true)))
        assertTrue(clicks.isEmpty())
        assertEquals(listOf(button.tap to true, button.tap to false), feedback)
    }

    @Test fun pokeDepthDoesNotCancelAnOtherwiseSteadyButtonPress() {
        router.update(listOf(touch(.1f, button)))
        router.update(listOf(touch(.1f).copy(point = Contact(1, .10f, 0f, .024f))))
        router.update(listOf(touch(.1f, up = true)))
        assertEquals(listOf(button.tap), clicks)
    }

    @Test fun aTrackHasOneOwnerAndIgnoresVerticalPokesWhileCollectingFineSteps() {
        router.update(listOf(touch(.1f, slider), touch(.2f, slider, 2)))
        router.update(listOf(touch(.1f).copy(point = Contact(1, .1003f, .012f, .02f)), touch(.23f, id = 2)))
        assertTrue(drags.isEmpty())
        for (i in 1..45) {
            router.update(listOf(touch(.10f + i * .0002f), touch(.23f, id = 2)))
        }
        assertTrue(drags.isNotEmpty())
        assertEquals(.009f, drags.map { it.second.x }.sum(), .00121f)
        assertTrue(drags.all { it.first == slider.drag && it.second.y == 0f && it.second.z == 0f })
    }

    @Test fun handoffAndWobbleCannotMoveThePanelByAccident() {
        val grip = SpatialInputs.Owners(null, "Dock/Handle")
        router.update(listOf(touch(.1f, grip)))
        router.update(listOf(touch(.101f)))
        router.update(listOf(touch(.099f)))
        router.update(listOf(touch(.56f)))
        router.update(listOf(touch(.561f)))
        assertTrue(drags.isEmpty())
        router.update(listOf(touch(.58f)))
        assertEquals(.02f, drags.single().second.x, .00001f)
    }
}
