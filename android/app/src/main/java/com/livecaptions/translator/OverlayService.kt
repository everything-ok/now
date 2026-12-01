package com.livecaptions.translator

import android.app.Notification
import android.app.NotificationChannel
import android.app.NotificationManager
import android.app.PendingIntent
import android.app.Service
import android.content.Intent
import android.content.pm.ServiceInfo
import android.graphics.PixelFormat
import android.os.Build
import android.os.IBinder
import android.provider.Settings
import android.util.Log
import android.view.Gravity
import android.view.MotionEvent
import android.view.View
import android.view.WindowManager
import android.widget.LinearLayout
import android.widget.TextView
import androidx.core.app.NotificationCompat
import kotlinx.coroutines.CoroutineScope
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.Job
import kotlinx.coroutines.SupervisorJob
import kotlinx.coroutines.cancel
import kotlinx.coroutines.launch

/**
 * Floating caption overlay: a borderless semi-transparent window showing the
 * most recent translated lines. Draggable, non-focusable, does not steal
 * touches outside its bounds (FLAG_NOT_TOUCH_MODAL).
 */
class OverlayService : Service() {

    companion object {
        const val TAG = "OverlayService"
        const val CHANNEL_ID = "overlay_channel"
        const val NOTIFICATION_ID = 2001
    }

    private lateinit var wm: WindowManager
    private var overlayView: LinearLayout? = null
    private var captionContainer: LinearLayout? = null
    private val textViews = mutableListOf<TextView>()

    private var layoutParams: WindowManager.LayoutParams? = null
    private val serviceScope = CoroutineScope(SupervisorJob() + Dispatchers.Main)
    private var collectJob: Job? = null

    override fun onBind(intent: Intent?): IBinder? = null

    override fun onCreate() {
        super.onCreate()
        Log.i(TAG, "OverlayService created")
        wm = getSystemService(WINDOW_SERVICE) as WindowManager

        // The preferences must be initialised before they are read. This
        // service can be started on its own (e.g. by the system after the
        // process was killed), so the initialisation cannot be assumed to
        // have happened in MainActivity.
        AppPrefs.init(applicationContext)

        // The service type has to be passed explicitly on Android 14 and
        // above: the type from the manifest is not applied automatically
        // any more, and a missing type makes startForeground() throw.
        try {
            if (Build.VERSION.SDK_INT >= Build.VERSION_CODES.UPSIDE_DOWN_CAKE) {
                startForeground(
                    NOTIFICATION_ID, buildNotification(),
                    ServiceInfo.FOREGROUND_SERVICE_TYPE_SPECIAL_USE
                )
            } else {
                startForeground(NOTIFICATION_ID, buildNotification())
            }
        } catch (e: Exception) {
            // A SecurityException here means the foreground service type
            // is not permitted. The overlay cannot run without the
            // service, so the failure is reported instead of crashing.
            Log.e(TAG, "startForeground failed: ${e.message}")
            stopSelf()
            return
        }

        if (!Settings.canDrawOverlays(this)) {
            Log.w(TAG, "SYSTEM_ALERT_WINDOW not granted, stopping self")
            stopSelf()
            return
        }
        setupOverlay()
        observeCaptions()
    }

    private fun buildNotification(): Notification {
        if (Build.VERSION.SDK_INT >= Build.VERSION_CODES.O) {
            val nm = getSystemService(NOTIFICATION_SERVICE) as NotificationManager
            nm.createNotificationChannel(
                NotificationChannel(
                    CHANNEL_ID, "悬浮字幕", NotificationManager.IMPORTANCE_LOW
                )
            )
        }
        val pi = PendingIntent.getActivity(
            this, 0,
            Intent(this, MainActivity::class.java),
            PendingIntent.FLAG_UPDATE_CURRENT or PendingIntent.FLAG_IMMUTABLE
        )
        return NotificationCompat.Builder(this, CHANNEL_ID)
            .setSmallIcon(android.R.drawable.ic_dialog_info)
            .setContentTitle(getString(R.string.app_name))
            .setContentText("悬浮字幕运行中")
            .setContentIntent(pi)
            .setOngoing(true)
            .build()
    }

    private fun setupOverlay() {
        val density = resources.displayMetrics.density
        overlayView = LinearLayout(this).apply {
            orientation = LinearLayout.VERTICAL
            setBackgroundColor(getColor(R.color.overlay_bg))
            alpha = 0.92f
            setPadding((10 * density).toInt(), (6 * density).toInt(),
                (10 * density).toInt(), (6 * density).toInt())
        }
        captionContainer = LinearLayout(this).apply {
            orientation = LinearLayout.VERTICAL
            overlayView!!.addView(this)
        }

        val type = WindowManager.LayoutParams.TYPE_APPLICATION_OVERLAY
        val params = WindowManager.LayoutParams(
            WindowManager.LayoutParams.WRAP_CONTENT,
            WindowManager.LayoutParams.WRAP_CONTENT,
            type,
            WindowManager.LayoutParams.FLAG_NOT_FOCUSABLE
                or WindowManager.LayoutParams.FLAG_NOT_TOUCH_MODAL
                or WindowManager.LayoutParams.FLAG_LAYOUT_NO_LIMITS,
            PixelFormat.TRANSLUCENT
        )
        params.gravity = Gravity.TOP or Gravity.START
        params.x = 40
        params.y = 300
        layoutParams = params

        // Drag to move.
        var downRawX = 0f
        var downRawY = 0f
        var startX = 0
        var startY = 0
        overlayView!!.setOnTouchListener { v, event ->
            when (event.action) {
                MotionEvent.ACTION_DOWN -> {
                    downRawX = event.rawX
                    downRawY = event.rawY
                    startX = params.x
                    startY = params.y
                    true
                }
                MotionEvent.ACTION_MOVE -> {
                    params.x = startX + (event.rawX - downRawX).toInt()
                    params.y = startY + (event.rawY - downRawY).toInt()
                    try {
                        wm.updateViewLayout(v, params)
                    } catch (e: Exception) {
                        Log.w(TAG, "updateViewLayout failed: ${e.message}")
                    }
                    true
                }
                else -> false
            }
        }

        try {
            wm.addView(overlayView, params)
            Log.i(TAG, "Overlay window added")
        } catch (e: Exception) {
            Log.e(TAG, "addView failed: ${e.message}")
            stopSelf()
        }
    }

    private fun observeCaptions() {
        collectJob = serviceScope.launch {
            TranslatorBus.captions.collect { render(it) }
        }
    }

    private fun render(captions: List<TranslatorBus.Caption>) {
        val container = captionContainer ?: return
        val maxLines = AppPrefs.overlayLines.coerceIn(1, 3)
        val visible = captions.take(maxLines)

        // The existing views are reused instead of being recreated: the
        // overlay is updated on every new caption, and creating a new
        // TextView for each line on each update allocates constantly and
        // makes the overlay flicker.
        while (textViews.size > visible.size) {
            val view = textViews.removeAt(textViews.size - 1)
            container.removeView(view)
        }
        while (textViews.size < visible.size) {
            val tv = TextView(this).apply {
                textSize = 14f
                setTextColor(0xFFFFFFFF.toInt())
            }
            container.addView(
                tv,
                LinearLayout.LayoutParams(
                    LinearLayout.LayoutParams.WRAP_CONTENT,
                    LinearLayout.LayoutParams.WRAP_CONTENT
                )
            )
            textViews.add(tv)
        }

        visible.forEachIndexed { index, c ->
            textViews[index].text = "${c.source}\n${c.translated}"
        }

        overlayView?.visibility =
            if (captions.isEmpty()) View.GONE else View.VISIBLE
    }

    override fun onStartCommand(intent: Intent?, flags: Int, startId: Int): Int {
        if (!Settings.canDrawOverlays(this)) stopSelf()
        return START_STICKY
    }

    override fun onDestroy() {
        collectJob?.cancel()
        serviceScope.cancel()
        try {
            overlayView?.let { wm.removeView(it) }
        } catch (e: Exception) {
            Log.w(TAG, "removeView failed: ${e.message}")
        }
        overlayView = null
        captionContainer = null
        Log.i(TAG, "OverlayService destroyed")
        super.onDestroy()
    }
}
