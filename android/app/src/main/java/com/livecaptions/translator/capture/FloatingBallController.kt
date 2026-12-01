package com.livecaptions.translator.capture

import android.accessibilityservice.AccessibilityService
import android.content.Context
import android.graphics.PixelFormat
import android.graphics.Rect
import android.os.Build
import android.os.Handler
import android.os.Looper
import android.util.Log
import android.view.Gravity
import android.view.MotionEvent
import android.view.View
import android.view.ViewConfiguration
import android.view.WindowManager
import android.view.accessibility.AccessibilityNodeInfo
import android.widget.TextView
import com.livecaptions.translator.R
import com.livecaptions.translator.TranslatorBus
import com.livecaptions.translator.translate.CodeFilter
import com.livecaptions.translator.translate.TextSanitizer
import com.livecaptions.translator.translate.TranslationClient
import kotlinx.coroutines.CoroutineScope
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.SupervisorJob
import kotlinx.coroutines.launch

/**
 * A floating ball that lets the user translate the text under it.
 *
 * This is the signature interaction of screen-translator:
 *   - drag the ball onto a word and release  -> translate that word
 *   - tap the ball                          -> toggle the caption overlay
 *   - double tap the ball                   -> rectangle selection mode
 *
 * The ball is implemented on top of the accessibility service, because it
 * needs to read the text of the node under the touch point - which only
 * the accessibility service can do.
 */
class FloatingBallController(
    private val service: AccessibilityService,
    private val scope: CoroutineScope
) {

    companion object {
        const val TAG = "FloatingBall"
    }

    private val wm = service.getSystemService(Context.WINDOW_SERVICE) as WindowManager
    private val handler = Handler(Looper.getMainLooper())

    private var ballView: View? = null
    private var params: WindowManager.LayoutParams? = null

    private var downRawX = 0f
    private var downRawY = 0f
    private var startX = 0
    private var startY = 0
    private var moved = false
    private var lastTapTime = 0L

    /** True when the ball is currently being dragged by the user. */
    var isDragging = false
        private set

    fun show() {
        if (ballView != null) return

        val density = service.resources.displayMetrics.density
        val size = (44 * density).toInt()

        val ball = TextView(service).apply {
            text = "译"
            textSize = 16f
            gravity = Gravity.CENTER
            setTextColor(0xFFFFFFFF.toInt())
            setBackgroundResource(R.drawable.floating_ball_bg)
        }

        val type = if (Build.VERSION.SDK_INT >= Build.VERSION_CODES.O) {
            WindowManager.LayoutParams.TYPE_APPLICATION_OVERLAY
        } else {
            @Suppress("DEPRECATION")
            WindowManager.LayoutParams.TYPE_PHONE
        }

        val p = WindowManager.LayoutParams(
            size, size,
            type,
            WindowManager.LayoutParams.FLAG_NOT_FOCUSABLE
                or WindowManager.LayoutParams.FLAG_LAYOUT_NO_LIMITS,
            PixelFormat.TRANSLUCENT
        )
        p.gravity = Gravity.TOP or Gravity.START
        p.x = (service.resources.displayMetrics.widthPixels - size * 4).coerceAtLeast(0)
        p.y = (service.resources.displayMetrics.heightPixels / 3).coerceAtLeast(0)

        ball.setOnTouchListener { _, event -> onTouch(event) }

        try {
            wm.addView(ball, p)
            ballView = ball
            params = p
            Log.i(TAG, "Floating ball added")
        } catch (e: Exception) {
            Log.e(TAG, "addView failed: ${e.message}")
        }
    }

    fun hide() {
        val view = ballView ?: return
        try {
            wm.removeView(view)
        } catch (e: Exception) {
            Log.w(TAG, "removeView failed: ${e.message}")
        }
        ballView = null
        params = null
    }

    private fun onTouch(event: MotionEvent): Boolean {
        val p = params ?: return false
        val view = ballView ?: return false

        when (event.action) {
            MotionEvent.ACTION_DOWN -> {
                downRawX = event.rawX
                downRawY = event.rawY
                startX = p.x
                startY = p.y
                moved = false
                isDragging = true
                return true
            }

            MotionEvent.ACTION_MOVE -> {
                val dx = event.rawX - downRawX
                val dy = event.rawY - downRawY
                // Ignore micro-movements so that a tap stays a tap.
                if (!moved && kotlin.math.abs(dx) < 12 && kotlin.math.abs(dy) < 12) {
                    return true
                }
                moved = true
                p.x = startX + dx.toInt()
                p.y = startY + dy.toInt()
                try {
                    wm.updateViewLayout(view, p)
                } catch (e: Exception) {
                    Log.w(TAG, "updateViewLayout failed: ${e.message}")
                }
                return true
            }

            MotionEvent.ACTION_UP -> {
                isDragging = false

                if (moved) {
                    // The ball was dropped on a word: translate it.
                    translateAt(event.rawX, event.rawY)
                } else {
                    // A tap: toggle the caption overlay.
                    val now = System.currentTimeMillis()
                    if (now - lastTapTime < ViewConfiguration.getDoubleTapTimeout()) {
                        lastTapTime = 0
                        onDoubleTap?.invoke()
                    } else {
                        lastTapTime = now
                        onTap?.invoke()
                    }
                }
                return true
            }
        }
        return false
    }

    /** Invoked when the user taps the ball. */
    var onTap: (() -> Unit)? = null

    /** Invoked when the user double taps the ball. */
    var onDoubleTap: (() -> Unit)? = null

    /**
     * Finds the smallest text node that contains the given point and
     * translates it.
     *
     * The accessibility tree is walked from the root; every node whose
     * bounds contain the point is collected, and the deepest (smallest)
     * one wins - that is the most specific word under the finger.
     */
    private fun translateAt(x: Float, y: Float) {
        val root = service.rootInActiveWindow ?: run {
            Log.w(TAG, "no root window")
            return
        }

        // The text is read while the node is still alive.
        //
        // The nodes cannot be kept until after the walk: the walk
        // recycles every child it visits, and a recycled node no longer
        // carries its text. Storing the nodes and reading them later
        // therefore returned nothing at all on the Android versions
        // where recycle() actually does something.
        val candidates = mutableListOf<Pair<String, Rect>>()
        collectTextNodes(root, x.toInt(), y.toInt(), candidates, depth = 0)
        if (candidates.isEmpty()) {            Log.w(TAG, "no text node under point")
            return
        }

        // The smallest node containing the point is the most specific one.
        val best = candidates.minByOrNull { it.second.width() * it.second.height() }
        if (best == null) return

        val text = best.first.trim()

        if (text.isEmpty()) {
            Log.w(TAG, "node has no text")
            return
        }

        Log.i(TAG, "translateAt -> $text")
        translate(text)
    }

    private fun collectTextNodes(
        node: AccessibilityNodeInfo,
        pointX: Int,
        pointY: Int,
        out: MutableList<Pair<String, Rect>>,
        depth: Int
    ) {
        if (depth > 10 || out.size > 200) return

        // A fresh rect per node: the bounds are read into it and then
        // copied into the result list.
        val rect = Rect()
        node.getBoundsInScreen(rect)
        // The node must actually contain the touch point. The previous
        // code tested rect.contains(0, 0), which is true for every node
        // that starts at the screen origin and false for every node
        // that does not - so the ball translated a random word instead
        // of the word under the finger.
        if (rect.contains(pointX, pointY) && rect.width() > 0 && rect.height() > 0) {
            val t = node.text?.toString()
            if (!t.isNullOrBlank() && t.length <= 300) {
                // Copy the rect: the node's own rect is reused by the walk.
                // The text is copied as well, because the node is
                // recycled as soon as the walk moves on.
                out.add(Pair(t, Rect(rect)))
            }
        }

        for (i in 0 until node.childCount) {
            val child = node.getChild(i) ?: continue
            collectTextNodes(child, pointX, pointY, out, depth + 1)
            child.recycle()
            if (out.size > 200) break
        }
    }

    private fun translate(text: String) {
        val prepared = TextSanitizer.sanitize(text)
        if (prepared.isEmpty() || CodeFilter.isCode(prepared)) return

        scope.launch {
            val result = TranslationClient.translate(prepared)
            TranslatorBus.postFinal(prepared, result)

            try {
                service.sendBroadcast(
                    android.content.Intent(CaptureAccessibilityService.ACTION_SELECTION).apply {
                        putExtra(CaptureAccessibilityService.EXTRA_SOURCE, prepared)
                        putExtra(CaptureAccessibilityService.EXTRA_TRANSLATED, result)
                        setPackage(service.packageName)
                    }
                )
            } catch (e: Exception) {
                Log.w(TAG, "broadcast failed: ${e.message}")
            }
        }
    }
}
