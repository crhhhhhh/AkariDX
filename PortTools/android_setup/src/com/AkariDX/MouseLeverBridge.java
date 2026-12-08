package com.AkariDX;

import android.app.Activity;
import android.os.Build;
import android.util.Log;
import android.view.ActionMode;
import android.view.InputDevice;
import android.view.KeyEvent;
import android.view.Menu;
import android.view.MenuItem;
import android.view.MotionEvent;
import android.view.SearchEvent;
import android.view.View;
import android.view.Window;
import android.view.WindowManager;
import android.view.accessibility.AccessibilityEvent;

/**
 * Native Android USB / Bluetooth HID Mouse & Simulated KB+Mouse Arcade Controller
 * lever capture bridge for AkariDX (Unity 5.6 Android).
 *
 * Solves two Unity 5.6 Android limitations:
 * 1. Input.mousePresent is always false on Unity 5.6 Android.
 * 2. Hover mouse movement (ACTION_HOVER_MOVE) does not update Input.mousePosition
 *    without holding a button, and screen-edge clamping loses relative dx sweeps.
 *
 * Uses Android 8+ Pointer Capture (View.requestPointerCapture + OnCapturedPointerListener)
 * for unbounded 1000Hz relative HID dx, plus a Window.Callback fallback reading
 * MotionEvent.AXIS_RELATIVE_X / ACTION_HOVER_MOVE (and optional HID Joystick AXIS_X).
 */
public class MouseLeverBridge {
    private static final String TAG = "AkariMouseLever";
    private static final Object LOCK = new Object();

    private static volatile boolean sInstalled = false;
    private static volatile Activity sActivity = null;
    private static volatile View sCaptureView = null;
    private static volatile boolean sCaptureAllowed = true;
    private static volatile boolean sMouseSeen = false;
    private static volatile boolean sPointerCaptured = false;

    private static float sAccumDeltaX = 0.0f;
    private static float sLastHoverX = 0.0f;
    private static boolean sHasLastHoverX = false;
    private static int sEventCount = 0;

    private static boolean sJoystickSeen = false;
    private static float sJoystickX = 0.0f;
    private static long sLastJoystickMs = 0L;

    public static void install(final Activity activity) {
        if (activity == null) return;
        if (sInstalled && sActivity == activity) return;
        sActivity = activity;
        sInstalled = true;

        activity.runOnUiThread(new Runnable() {
            @Override
            public void run() {
                try {
                    Window win = activity.getWindow();
                    if (win != null) {
                        Window.Callback orig = win.getCallback();
                        if (orig != null && !(orig instanceof LeverWindowCallback)) {
                            win.setCallback(new LeverWindowCallback(orig));
                        }
                    }

                    View content = activity.findViewById(android.R.id.content);
                    if (content == null && win != null) {
                        content = win.getDecorView();
                    }
                    sCaptureView = content;

                    if (content != null && Build.VERSION.SDK_INT >= 26) {
                        content.setFocusable(true);
                        content.setFocusableInTouchMode(true);
                        content.setOnCapturedPointerListener(new View.OnCapturedPointerListener() {
                            @Override
                            public boolean onCapturedPointer(View view, MotionEvent ev) {
                                return handleCapturedPointer(ev);
                            }
                        });
                    }
                    Log.i(TAG, "MouseLeverBridge installed (API " + Build.VERSION.SDK_INT + ")");
                } catch (Throwable t) {
                    Log.w(TAG, "MouseLeverBridge install warning: " + t.getMessage());
                }
            }
        });
    }

    public static void setCaptureAllowed(final Activity activity, final boolean allowed) {
        sCaptureAllowed = allowed;
        if (activity == null || Build.VERSION.SDK_INT < 26) return;
        activity.runOnUiThread(new Runnable() {
            @Override
            public void run() {
                updatePointerCaptureOnUiThread();
            }
        });
    }

    private static void updatePointerCaptureOnUiThread() {
        if (Build.VERSION.SDK_INT < 26) return;
        View v = sCaptureView;
        if (v == null) return;
        try {
            boolean want = sCaptureAllowed && sMouseSeen;
            boolean has = v.hasPointerCapture();
            sPointerCaptured = has;
            if (want && !has && v.hasWindowFocus()) {
                v.requestFocus();
                v.requestPointerCapture();
                sPointerCaptured = v.hasPointerCapture();
                Log.i(TAG, "Pointer capture requested -> " + sPointerCaptured);
            } else if (!want && has) {
                v.releasePointerCapture();
                sPointerCaptured = false;
                sHasLastHoverX = false;
                Log.i(TAG, "Pointer capture released");
            }
        } catch (Throwable t) {
            Log.w(TAG, "Pointer capture toggle warning: " + t.getMessage());
        }
    }

    private static boolean handleCapturedPointer(MotionEvent ev) {
        if (ev == null) return false;
        int action = ev.getActionMasked();
        if (action == MotionEvent.ACTION_MOVE || action == MotionEvent.ACTION_HOVER_MOVE) {
            float dx = 0.0f;
            int hist = ev.getHistorySize();
            for (int i = 0; i < hist; i++) {
                dx += ev.getHistoricalX(i);
            }
            dx += ev.getX();
            if (dx != 0.0f) {
                synchronized (LOCK) {
                    sAccumDeltaX += dx;
                    sEventCount++;
                    sPointerCaptured = true;
                }
            }
            return true;
        }
        return false;
    }

    private static void inspectTrackballMotion(MotionEvent ev) {
        if (ev == null) return;
        float dx = 0.0f;
        int hist = ev.getHistorySize();
        for (int i = 0; i < hist; i++) {
            dx += ev.getHistoricalX(i);
        }
        dx += ev.getX();
        if (dx != 0.0f) {
            // Android Trackball X is normalized roughly -1..+1 per detent; scale to match mouse dx
            synchronized (LOCK) {
                sAccumDeltaX += dx * 48.0f;
                sEventCount++;
            }
        }
    }

    private static void inspectGenericMotion(MotionEvent ev) {
        if (ev == null) return;
        int src = ev.getSource();

        // 0. Trackball / Relative-X-only HID device (composite KB+Mouse without BTN_LEFT!)
        if ((src & InputDevice.SOURCE_TRACKBALL) == InputDevice.SOURCE_TRACKBALL) {
            inspectTrackballMotion(ev);
            return;
        }

        // 1. USB / Bluetooth HID Mouse or Simulated KB+Mouse Arcade Controller
        boolean isMouse =
                (src & InputDevice.SOURCE_MOUSE) == InputDevice.SOURCE_MOUSE ||
                (src & InputDevice.SOURCE_MOUSE_RELATIVE) == InputDevice.SOURCE_MOUSE_RELATIVE ||
                (src & InputDevice.SOURCE_TOUCHPAD) == InputDevice.SOURCE_TOUCHPAD;

        if (isMouse) {
            int action = ev.getActionMasked();
            if (action == MotionEvent.ACTION_HOVER_MOVE || action == MotionEvent.ACTION_MOVE) {
                float dx = 0.0f;
                if (Build.VERSION.SDK_INT >= 24) {
                    int hist = ev.getHistorySize();
                    for (int i = 0; i < hist; i++) {
                        dx += ev.getHistoricalAxisValue(MotionEvent.AXIS_RELATIVE_X, i);
                    }
                    dx += ev.getAxisValue(MotionEvent.AXIS_RELATIVE_X);
                }

                float curX = ev.getX();
                if (dx == 0.0f) {
                    if (sHasLastHoverX) {
                        dx = curX - sLastHoverX;
                    }
                }
                sLastHoverX = curX;
                sHasLastHoverX = true;

                boolean firstMouse = !sMouseSeen;
                sMouseSeen = true;

                if (dx != 0.0f) {
                    synchronized (LOCK) {
                        sAccumDeltaX += dx;
                        sEventCount++;
                    }
                }

                // Request unbounded pointer capture once mouse/controller motion is confirmed
                if (Build.VERSION.SDK_INT >= 26 && sCaptureAllowed && (firstMouse || !sPointerCaptured)) {
                    updatePointerCaptureOnUiThread();
                }
            } else if (action == MotionEvent.ACTION_HOVER_EXIT) {
                sHasLastHoverX = false;
            }
            return;
        }

        // 2. Optional HID Joystick / Gamepad / Rotary Encoder axis fallback
        boolean isJoy = (src & InputDevice.SOURCE_JOYSTICK) == InputDevice.SOURCE_JOYSTICK ||
                        (src & InputDevice.SOURCE_GAMEPAD) == InputDevice.SOURCE_GAMEPAD;
        if (isJoy && ev.getActionMasked() == MotionEvent.ACTION_MOVE) {
            float ax = ev.getAxisValue(MotionEvent.AXIS_X);
            if (Math.abs(ax) < 0.001f) {
                float rx = ev.getAxisValue(MotionEvent.AXIS_Z);
                if (Math.abs(rx) > 0.001f) ax = rx;
            }
            if (Math.abs(ax) < 0.001f) {
                float rrx = ev.getAxisValue(MotionEvent.AXIS_RX);
                if (Math.abs(rrx) > 0.001f) ax = rrx;
            }
            synchronized (LOCK) {
                sJoystickX = ax;
                sJoystickSeen = true;
                sLastJoystickMs = System.currentTimeMillis();
                sEventCount++;
            }
            return;
        }

        // 3. Catch-all for any non-touchstep AXIS_RELATIVE_X / AXIS_SCROLL (e.g. rotary/custom HID)
        if ((src & InputDevice.SOURCE_TOUCHSCREEN) == 0 && Build.VERSION.SDK_INT >= 24) {
            float rdx = ev.getAxisValue(MotionEvent.AXIS_RELATIVE_X);
            if (rdx == 0.0f) rdx = ev.getAxisValue(MotionEvent.AXIS_SCROLL) * 24.0f;
            if (rdx != 0.0f) {
                synchronized (LOCK) {
                    sAccumDeltaX += rdx;
                    sEventCount++;
                }
            }
        }
    }

    public static String getExternalInputSummary() {
        try {
            int[] ids = InputDevice.getDeviceIds();
            if (ids == null || ids.length == 0) return "";
            StringBuilder sb = new StringBuilder();
            for (int i = 0; i < ids.length; i++) {
                InputDevice dev = InputDevice.getDevice(ids[i]);
                if (dev == null || dev.isVirtual()) continue;
                int vid = dev.getVendorId();
                int pid = dev.getProductId();
                if (vid == 0 && pid == 0) continue;
                int src = dev.getSources();
                boolean interesting =
                        (src & InputDevice.SOURCE_KEYBOARD) == InputDevice.SOURCE_KEYBOARD ||
                        (src & InputDevice.SOURCE_MOUSE) == InputDevice.SOURCE_MOUSE ||
                        (src & InputDevice.SOURCE_MOUSE_RELATIVE) == InputDevice.SOURCE_MOUSE_RELATIVE ||
                        (src & InputDevice.SOURCE_TRACKBALL) == InputDevice.SOURCE_TRACKBALL ||
                        (src & InputDevice.SOURCE_JOYSTICK) == InputDevice.SOURCE_JOYSTICK ||
                        (src & InputDevice.SOURCE_GAMEPAD) == InputDevice.SOURCE_GAMEPAD;
                if (!interesting) continue;
                if (sb.length() > 0) sb.append(" | ");
                StringBuilder tags = new StringBuilder();
                if ((src & InputDevice.SOURCE_KEYBOARD) == InputDevice.SOURCE_KEYBOARD) tags.append("KB");
                if ((src & InputDevice.SOURCE_MOUSE) == InputDevice.SOURCE_MOUSE) tags.append(tags.length() > 0 ? "+MS" : "MS");
                if ((src & InputDevice.SOURCE_TRACKBALL) == InputDevice.SOURCE_TRACKBALL) tags.append(tags.length() > 0 ? "+TB" : "TB");
                if ((src & InputDevice.SOURCE_JOYSTICK) == InputDevice.SOURCE_JOYSTICK) tags.append(tags.length() > 0 ? "+JOY" : "JOY");
                int axisCnt = (dev.getMotionRanges() != null) ? dev.getMotionRanges().size() : 0;
                sb.append(String.format("%04X:%04X[%s,%d轴]", vid, pid, tags.toString(), axisCnt));
            }
            return sb.toString();
        } catch (Throwable t) {
            return "";
        }
    }

    // ---- Static zero-allocation polling API called by C# OngekiTouchUI ----

    public static float consumeDeltaX() {
        synchronized (LOCK) {
            float d = sAccumDeltaX;
            sAccumDeltaX = 0.0f;
            return d;
        }
    }

    public static boolean isJoystickActive() {
        synchronized (LOCK) {
            return sJoystickSeen && (System.currentTimeMillis() - sLastJoystickMs) < 3000L;
        }
    }

    public static float getJoystickX() {
        synchronized (LOCK) {
            return sJoystickX;
        }
    }

    public static int getEventCount() {
        synchronized (LOCK) {
            return sEventCount;
        }
    }

    public static boolean isPointerCaptured() {
        return sPointerCaptured;
    }

    // ---- Transparent Window.Callback wrapper (forwards 100% of events to Unity) ----

    private static class LeverWindowCallback implements Window.Callback {
        private final Window.Callback mBase;

        LeverWindowCallback(Window.Callback base) {
            this.mBase = base;
        }

        @Override
        public boolean dispatchKeyEvent(KeyEvent event) {
            return mBase.dispatchKeyEvent(event);
        }

        @Override
        public boolean dispatchKeyShortcutEvent(KeyEvent event) {
            return mBase.dispatchKeyShortcutEvent(event);
        }

        @Override
        public boolean dispatchTouchEvent(MotionEvent event) {
            if (event != null) {
                int src = event.getSource();
                if ((src & InputDevice.SOURCE_MOUSE) == InputDevice.SOURCE_MOUSE) {
                    inspectGenericMotion(event);
                }
            }
            return mBase.dispatchTouchEvent(event);
        }

        @Override
        public boolean dispatchTrackballEvent(MotionEvent event) {
            inspectTrackballMotion(event);
            return mBase.dispatchTrackballEvent(event);
        }

        @Override
        public boolean dispatchGenericMotionEvent(MotionEvent event) {
            inspectGenericMotion(event);
            return mBase.dispatchGenericMotionEvent(event);
        }

        @Override
        public boolean dispatchPopulateAccessibilityEvent(AccessibilityEvent event) {
            return mBase.dispatchPopulateAccessibilityEvent(event);
        }

        @Override
        public View onCreatePanelView(int featureId) {
            return mBase.onCreatePanelView(featureId);
        }

        @Override
        public boolean onCreatePanelMenu(int featureId, Menu menu) {
            return mBase.onCreatePanelMenu(featureId, menu);
        }

        @Override
        public boolean onPreparePanel(int featureId, View view, Menu menu) {
            return mBase.onPreparePanel(featureId, view, menu);
        }

        @Override
        public boolean onMenuOpened(int featureId, Menu menu) {
            return mBase.onMenuOpened(featureId, menu);
        }

        @Override
        public boolean onMenuItemSelected(int featureId, MenuItem item) {
            return mBase.onMenuItemSelected(featureId, item);
        }

        @Override
        public void onWindowAttributesChanged(WindowManager.LayoutParams attrs) {
            mBase.onWindowAttributesChanged(attrs);
        }

        @Override
        public void onContentChanged() {
            mBase.onContentChanged();
        }

        @Override
        public void onWindowFocusChanged(boolean hasFocus) {
            mBase.onWindowFocusChanged(hasFocus);
            if (hasFocus && sCaptureAllowed && sMouseSeen) {
                updatePointerCaptureOnUiThread();
            } else if (!hasFocus) {
                sPointerCaptured = false;
            }
        }

        @Override
        public void onAttachedToWindow() {
            mBase.onAttachedToWindow();
        }

        @Override
        public void onDetachedFromWindow() {
            mBase.onDetachedFromWindow();
        }

        @Override
        public void onPanelClosed(int featureId, Menu menu) {
            mBase.onPanelClosed(featureId, menu);
        }

        @Override
        public boolean onSearchRequested() {
            return mBase.onSearchRequested();
        }

        @Override
        public boolean onSearchRequested(SearchEvent searchEvent) {
            if (Build.VERSION.SDK_INT >= 23) {
                return mBase.onSearchRequested(searchEvent);
            }
            return false;
        }

        @Override
        public ActionMode onWindowStartingActionMode(ActionMode.Callback callback) {
            return mBase.onWindowStartingActionMode(callback);
        }

        @Override
        public ActionMode onWindowStartingActionMode(ActionMode.Callback callback, int type) {
            if (Build.VERSION.SDK_INT >= 23) {
                return mBase.onWindowStartingActionMode(callback, type);
            }
            return null;
        }

        @Override
        public void onActionModeStarted(ActionMode mode) {
            mBase.onActionModeStarted(mode);
        }

        @Override
        public void onActionModeFinished(ActionMode mode) {
            mBase.onActionModeFinished(mode);
        }

        @Override
        public void onPointerCaptureChanged(boolean hasCapture) {
            sPointerCaptured = hasCapture;
            if (Build.VERSION.SDK_INT >= 26) {
                mBase.onPointerCaptureChanged(hasCapture);
            }
        }
    }
}
