package com.AkariDX;

import android.Manifest;
import android.app.Activity;
import android.content.Intent;
import android.content.pm.PackageManager;
import android.database.Cursor;
import android.graphics.Canvas;
import android.graphics.Color;
import android.graphics.LinearGradient;
import android.graphics.Paint;
import android.graphics.Path;
import android.graphics.RectF;
import android.graphics.Shader;
import android.graphics.Typeface;
import android.graphics.drawable.GradientDrawable;
import android.net.Uri;
import android.os.Build;
import android.os.Bundle;
import android.os.Environment;
import android.os.Handler;
import android.os.Looper;
import android.provider.OpenableColumns;
import android.provider.Settings;
import android.util.Log;
import android.util.TypedValue;
import android.view.Gravity;
import android.view.View;
import android.view.ViewGroup;
import android.view.Window;
import android.view.WindowManager;
import android.widget.Button;
import android.widget.LinearLayout;
import android.widget.ProgressBar;
import android.widget.ScrollView;
import android.widget.TextView;
import android.widget.Toast;

import java.io.BufferedInputStream;
import java.io.BufferedOutputStream;
import java.io.File;
import java.io.FileInputStream;
import java.io.FileOutputStream;
import java.io.FilterInputStream;
import java.io.IOException;
import java.io.InputStream;
import java.util.Locale;
import java.util.concurrent.atomic.AtomicBoolean;
import java.util.zip.ZipEntry;
import java.util.zip.ZipInputStream;

public class SetupActivity extends Activity {
    private static final String TAG = "OngekiSetup";
    private static final String OBB_FILENAME = "main.1.com.AkariDX.obb";
    private static final long MIN_OBB_SIZE = 100L * 1024L * 1024L; // 100 MB sanity floor
    private static final int MIN_OVERRIDE_FILES = 100;
    private static final int REQ_PICK_FILE = 1001;
    private static final int REQ_LEGACY_PERM = 1002;
    private static final int IO_BUFFER_SIZE = 256 * 1024;

    private final Handler uiHandler = new Handler(Looper.getMainLooper());
    private final AtomicBoolean isExtracting = new AtomicBoolean(false);
    private boolean forceSetup = false;

    // UI references
    private TextView tvPermStatus;
    private Button btnGrantPerm;
    private TextView tvObbStatus;
    private TextView tvOverrideStatus;
    private TextView tvPcDataStatus;
    private Button btnPickFile;
    private Button btnScanDownload;
    private Button btnPickGameFile;
    private Button btnRefreshStatus;
    private LinearLayout progressCard;
    private ProgressBar progressBar;
    private TextView tvProgressTitle;
    private TextView tvProgressDetail;
    private TextView tvLogBox;
    private Button btnLaunchGame;

    @Override
    protected void onCreate(Bundle savedInstanceState) {
        super.onCreate(savedInstanceState);
        forceSetup = getIntent() != null && getIntent().getBooleanExtra("force_setup", false);

        // Fast-path: if already imported (OBB + overrides + ini + StreamingAssets) & storage permission ready, jump straight into Unity!
        if (!forceSetup && hasStoragePermission() && isAllRequiredResourcesReady()) {
            Log.i(TAG, "All required resources & permissions ready — launching UnityPlayerActivity directly.");
            launchUnity();
            return;
        }

        requestWindowFeature(Window.FEATURE_NO_TITLE);
        if (Build.VERSION.SDK_INT >= 21) {
            getWindow().setStatusBarColor(Color.parseColor("#0B1020"));
            getWindow().setNavigationBarColor(Color.parseColor("#0B1020"));
        }

        buildUi();
        refreshStatus();
    }

    @Override
    protected void onResume() {
        super.onResume();
        if (tvPermStatus == null) return;
        refreshStatus();
        // If user just returned from granting permission and all required resources are already on disk (not forceSetup), launch immediately!
        if (!forceSetup && !isExtracting.get() && hasStoragePermission() && isAllRequiredResourcesReady()) {
            launchUnity();
        }
    }

    private File getGameRootDir() {
        File ext = Environment.getExternalStorageDirectory();
        File akari = new File(ext, "AkariDX");
        if (akari.exists()) return akari;
        File legacy = new File(ext, "OngekiDX");
        if (legacy.exists()) return legacy;
        return akari;
    }

    private File getTargetObbFile() {
        File obbDir = getObbDir();
        if (obbDir == null) {
            obbDir = new File(Environment.getExternalStorageDirectory(), "Android/obb/" + getPackageName());
        }
        return new File(obbDir, OBB_FILENAME);
    }

    private boolean hasStoragePermission() {
        if (Build.VERSION.SDK_INT >= 30) {
            if (Environment.isExternalStorageManager()) {
                return true;
            }
            // Fallback check in case ROM grants legacy read/write for targetSdk 25
            if (checkSelfPermission(Manifest.permission.WRITE_EXTERNAL_STORAGE) == PackageManager.PERMISSION_GRANTED) {
                File root = getGameRootDir();
                if (root.exists() && root.canRead()) {
                    return true;
                }
            }
            return false;
        } else if (Build.VERSION.SDK_INT >= 23) {
            return checkSelfPermission(Manifest.permission.WRITE_EXTERNAL_STORAGE) == PackageManager.PERMISSION_GRANTED
                    && checkSelfPermission(Manifest.permission.READ_EXTERNAL_STORAGE) == PackageManager.PERMISSION_GRANTED;
        }
        return true;
    }

    private boolean isObbReady() {
        File obb = getTargetObbFile();
        return obb.exists() && obb.isFile() && obb.length() >= MIN_OBB_SIZE;
    }

    private int countOverrideFiles() {
        File dir = new File(getGameRootDir(), "android_ab_override");
        if (!dir.exists() || !dir.isDirectory()) return 0;
        String[] list = dir.list();
        return list == null ? 0 : list.length;
    }

    private boolean isIniReady() {
        File ini = new File(getGameRootDir(), "mu3.ini");
        return ini.exists() && ini.length() > 10;
    }

    private boolean isCoreResourcesReady() {
        return isObbReady() && countOverrideFiles() >= MIN_OVERRIDE_FILES && isIniReady();
    }

    private boolean isAllRequiredResourcesReady() {
        return isCoreResourcesReady() && isStreamingAssetsReady();
    }

    private boolean isStreamingAssetsReady() {
        File sa = new File(getGameRootDir(), "mu3_Data/StreamingAssets");
        if (!sa.exists() || !sa.isDirectory()) return false;
        File assets = new File(sa, "assets");
        File db = new File(sa, "DB");
        return (assets.exists() && assets.isDirectory()) || (db.exists() && db.isDirectory());
    }

    private int countOptionPacks() {
        File opt = new File(getGameRootDir(), "option");
        if (!opt.exists() || !opt.isDirectory()) return 0;
        File[] children = opt.listFiles();
        if (children == null) return 0;
        int n = 0;
        for (File f : children) {
            if (f.isDirectory() && f.getName().length() >= 2 && (f.getName().startsWith("A") || f.getName().startsWith("a"))) {
                n++;
            }
        }
        return n;
    }

    private void launchUnity() {
        Intent i = new Intent();
        i.setClassName(this, "com.unity3d.player.UnityPlayerActivity");
        i.addFlags(Intent.FLAG_ACTIVITY_NO_ANIMATION);
        startActivity(i);
        finish();
        overridePendingTransition(0, 0);
    }

    // ==================== Programmatic Dark ONGEKI Re:Fresh UI ====================

    private int dp(int v) {
        return (int) TypedValue.applyDimension(TypedValue.COMPLEX_UNIT_DIP, v, getResources().getDisplayMetrics());
    }

    private GradientDrawable roundBox(int fillColor, int strokeColor, int strokeDp, int radiusDp) {
        GradientDrawable d = new GradientDrawable();
        d.setColor(fillColor);
        d.setCornerRadius(dp(radiusDp));
        if (strokeDp > 0) {
            d.setStroke(dp(strokeDp), strokeColor);
        }
        return d;
    }

    // Custom hardware-accelerated ONGEKI Re:Fresh Hero Banner (speed stripes + halftone dots + prism stars + spectrum bar)
    private static final class FreshHeroBanner extends View {
        private final Paint pBg = new Paint(Paint.ANTI_ALIAS_FLAG);
        private final Paint pStripe = new Paint(Paint.ANTI_ALIAS_FLAG);
        private final Paint pDot = new Paint(Paint.ANTI_ALIAS_FLAG);
        private final Paint pStar = new Paint(Paint.ANTI_ALIAS_FLAG);
        private final Paint pBar = new Paint(Paint.ANTI_ALIAS_FLAG);
        private final Paint pStroke = new Paint(Paint.ANTI_ALIAS_FLAG);
        private final Paint pTitle = new Paint(Paint.ANTI_ALIAS_FLAG);
        private final Paint pSub = new Paint(Paint.ANTI_ALIAS_FLAG);
        private final Paint pBadgeBg = new Paint(Paint.ANTI_ALIAS_FLAG);
        private final Paint pBadgeTxt = new Paint(Paint.ANTI_ALIAS_FLAG);
        private final RectF rc = new RectF();
        private final Path clipPath = new Path();
        private final float density;

        FreshHeroBanner(android.content.Context ctx) {
            super(ctx);
            density = ctx.getResources().getDisplayMetrics().density;
            pStripe.setColor(Color.argb(26, 125, 236, 255));
            pDot.setColor(Color.argb(56, 255, 110, 185));
            pStar.setColor(Color.argb(220, 255, 250, 210));
            pStroke.setStyle(Paint.Style.STROKE);
            pStroke.setStrokeWidth(1.5f * density);
            pStroke.setColor(Color.argb(175, 56, 218, 255));
            pTitle.setColor(Color.WHITE);
            pTitle.setTypeface(Typeface.DEFAULT_BOLD);
            pTitle.setTextSize(24f * density);
            pSub.setColor(Color.parseColor("#9EF8EC"));
            pSub.setTypeface(Typeface.DEFAULT_BOLD);
            pSub.setTextSize(12.5f * density);
            pBadgeBg.setColor(Color.argb(150, 12, 24, 48));
            pBadgeTxt.setColor(Color.parseColor("#E0F7FF"));
            pBadgeTxt.setTypeface(Typeface.DEFAULT_BOLD);
            pBadgeTxt.setTextSize(10.5f * density);
        }

        private void drawSparkle(Canvas c, float cx, float cy, float r) {
            Path sp = new Path();
            float ir = r * 0.24f;
            sp.moveTo(cx, cy - r);
            sp.lineTo(cx + ir, cy - ir);
            sp.lineTo(cx + r, cy);
            sp.lineTo(cx + ir, cy + ir);
            sp.lineTo(cx, cy + r);
            sp.lineTo(cx - ir, cy + ir);
            sp.lineTo(cx - r, cy);
            sp.lineTo(cx - ir, cy - ir);
            sp.close();
            c.drawPath(sp, pStar);
        }

        @Override
        protected void onDraw(Canvas c) {
            float w = getWidth();
            float h = getHeight();
            if (w <= 0 || h <= 0) return;
            float rad = 16f * density;
            rc.set(1f, 1f, w - 1f, h - 1f);
            clipPath.reset();
            clipPath.addRoundRect(rc, rad, rad, Path.Direction.CW);

            c.save();
            c.clipPath(clipPath);

            pBg.setShader(new LinearGradient(0f, 0f, w, h,
                    new int[] { Color.parseColor("#0E1A3B"), Color.parseColor("#103B5E"), Color.parseColor("#4B174E") },
                    new float[] { 0f, 0.56f, 1f }, Shader.TileMode.CLAMP));
            c.drawRect(rc, pBg);

            // Diagonal ONGEKI pop racing speed stripes
            float step = 30f * density;
            float sw = 10f * density;
            for (float sx = -h; sx < w + h; sx += step) {
                Path st = new Path();
                st.moveTo(sx, h);
                st.lineTo(sx + sw, h);
                st.lineTo(sx + sw + h * 0.55f, 0f);
                st.lineTo(sx + h * 0.55f, 0f);
                st.close();
                c.drawPath(st, pStripe);
            }

            // Right-side halftone dot pattern
            float cell = 11f * density;
            for (float x = w * 0.44f; x < w; x += cell) {
                float fade = (x - w * 0.44f) / (w * 0.56f);
                float dr = (0.7f + fade * 1.9f) * density;
                for (float y = cell * 0.5f; y < h - 8f * density; y += cell) {
                    c.drawCircle(x, y, dr, pDot);
                }
            }

            // 4-point Re:Fresh prism stars
            drawSparkle(c, w * 0.84f, h * 0.30f, 11f * density);
            drawSparkle(c, w * 0.91f, h * 0.58f, 7.5f * density);
            drawSparkle(c, w * 0.76f, h * 0.54f, 6f * density);

            // Bottom 4-color Re:Fresh spectrum bar
            float barH = 4.5f * density;
            pBar.setShader(new LinearGradient(0f, 0f, w, 0f,
                    new int[] { Color.parseColor("#FF3B8D"), Color.parseColor("#1CCEFF"), Color.parseColor("#2EE8A5"), Color.parseColor("#FFD43B") },
                    null, Shader.TileMode.CLAMP));
            c.drawRect(0f, h - barH, w, h, pBar);

            // Title + subtitle + feature pills
            float padX = 18f * density;
            c.drawText("AkariDX", padX, 36f * density, pTitle);
            c.drawText("资源导入向导", padX, 58f * density, pSub);

            String[] badges = new String[] { "Ver. 1.50", "@Roxycrhhh", "B站 675277794" };
            float bx = padX;
            float by = 72f * density;
            float bh = 22f * density;
            for (String b : badges) {
                float tw = pBadgeTxt.measureText(b);
                float bw = tw + 16f * density;
                if (bx + bw > w - padX) break;
                RectF br = new RectF(bx, by, bx + bw, by + bh);
                c.drawRoundRect(br, 11f * density, 11f * density, pBadgeBg);
                c.drawText(b, bx + 8f * density, by + 15f * density, pBadgeTxt);
                bx += bw + 7f * density;
            }

            c.restore();
            c.drawRoundRect(rc, rad, rad, pStroke);
        }
    }

    private LinearLayout makeCard(LinearLayout parent) {
        LinearLayout card = new LinearLayout(this);
        card.setOrientation(LinearLayout.VERTICAL);
        card.setBackground(roundBox(Color.parseColor("#111A30"), Color.parseColor("#26436E"), 1, 14));
        card.setPadding(dp(18), dp(16), dp(18), dp(16));
        LinearLayout.LayoutParams lp = new LinearLayout.LayoutParams(
                ViewGroup.LayoutParams.MATCH_PARENT, ViewGroup.LayoutParams.WRAP_CONTENT);
        lp.bottomMargin = dp(14);
        parent.addView(card, lp);
        return card;
    }

    private TextView makeSectionTitle(LinearLayout parent, String text) {
        TextView tv = new TextView(this);
        tv.setText("✦ " + text);
        tv.setTextColor(Color.parseColor("#5CEBFF"));
        tv.setTextSize(TypedValue.COMPLEX_UNIT_SP, 15);
        tv.setTypeface(Typeface.DEFAULT_BOLD);
        LinearLayout.LayoutParams lp = new LinearLayout.LayoutParams(
                ViewGroup.LayoutParams.MATCH_PARENT, ViewGroup.LayoutParams.WRAP_CONTENT);
        lp.bottomMargin = dp(8);
        parent.addView(tv, lp);
        return tv;
    }

    private Button makeStyledButton(String label, int bgColor, int strokeColor, int textColor) {
        Button b = new Button(this);
        b.setText(label);
        b.setAllCaps(false);
        b.setTextColor(textColor);
        b.setTextSize(TypedValue.COMPLEX_UNIT_SP, 15);
        b.setTypeface(Typeface.DEFAULT_BOLD);
        b.setBackground(roundBox(bgColor, strokeColor, 1, 12));
        b.setPadding(dp(16), dp(12), dp(16), dp(12));
        return b;
    }

    private void buildUi() {
        ScrollView scroll = new ScrollView(this);
        scroll.setBackgroundColor(Color.parseColor("#070C18"));
        scroll.setFillViewport(true);

        LinearLayout outer = new LinearLayout(this);
        outer.setOrientation(LinearLayout.VERTICAL);
        outer.setGravity(Gravity.CENTER_HORIZONTAL);
        outer.setPadding(dp(18), dp(22), dp(18), dp(26));
        scroll.addView(outer, new ViewGroup.LayoutParams(
                ViewGroup.LayoutParams.MATCH_PARENT, ViewGroup.LayoutParams.WRAP_CONTENT));

        // Constrain max width nicely on tablets
        LinearLayout col = new LinearLayout(this);
        col.setOrientation(LinearLayout.VERTICAL);
        int maxW = Math.min(getResources().getDisplayMetrics().widthPixels - dp(36), dp(640));
        outer.addView(col, new LinearLayout.LayoutParams(maxW, ViewGroup.LayoutParams.WRAP_CONTENT));

        // AkariDX Hero Banner
        FreshHeroBanner banner = new FreshHeroBanner(this);
        LinearLayout.LayoutParams banLp = new LinearLayout.LayoutParams(
                ViewGroup.LayoutParams.MATCH_PARENT, dp(108));
        banLp.bottomMargin = dp(12);
        col.addView(banner, banLp);

        // Legal Disclaimer Banner
        TextView tvNotice = new TextView(this);
        tvNotice.setText("声明：本软件不提供游戏本体，请自行准备 PC 端资源后导入。");
        tvNotice.setTextColor(Color.parseColor("#FDE68A"));
        tvNotice.setTextSize(TypedValue.COMPLEX_UNIT_SP, 13);
        tvNotice.setLineSpacing(dp(2), 1.0f);
        tvNotice.setPadding(dp(14), dp(10), dp(14), dp(10));
        tvNotice.setBackground(roundBox(Color.parseColor("#2A1F0A"), Color.parseColor("#D97706"), 1, 12));
        LinearLayout.LayoutParams noticeLp = new LinearLayout.LayoutParams(
                ViewGroup.LayoutParams.MATCH_PARENT, ViewGroup.LayoutParams.WRAP_CONTENT);
        noticeLp.bottomMargin = dp(12);
        col.addView(tvNotice, noticeLp);

        // Card 1: Storage Permission
        LinearLayout permCard = makeCard(col);
        makeSectionTitle(permCard, "1. 存储权限");
        tvPermStatus = new TextView(this);
        tvPermStatus.setTextSize(TypedValue.COMPLEX_UNIT_SP, 14);
        tvPermStatus.setTextColor(Color.parseColor("#E2E8F0"));
        permCard.addView(tvPermStatus);

        btnGrantPerm = makeStyledButton("授予所有文件访问权限",
                Color.parseColor("#1D4ED8"), Color.parseColor("#60A5FA"), Color.WHITE);
        LinearLayout.LayoutParams permBtnLp = new LinearLayout.LayoutParams(
                ViewGroup.LayoutParams.MATCH_PARENT, ViewGroup.LayoutParams.WRAP_CONTENT);
        permBtnLp.topMargin = dp(10);
        permCard.addView(btnGrantPerm, permBtnLp);
        btnGrantPerm.setOnClickListener(new View.OnClickListener() {
            @Override
            public void onClick(View v) {
                requestStoragePermissions();
            }
        });

        // Card 2: Android Core Runtime Pack (OBB + GLES3 Overrides)
        LinearLayout coreCard = makeCard(col);
        makeSectionTitle(coreCard, "2. 安卓核心包");

        tvObbStatus = new TextView(this);
        tvObbStatus.setTextSize(TypedValue.COMPLEX_UNIT_SP, 14);
        tvObbStatus.setPadding(0, dp(2), 0, dp(2));
        coreCard.addView(tvObbStatus);

        tvOverrideStatus = new TextView(this);
        tvOverrideStatus.setTextSize(TypedValue.COMPLEX_UNIT_SP, 14);
        tvOverrideStatus.setPadding(0, dp(2), 0, dp(10));
        coreCard.addView(tvOverrideStatus);

        btnPickFile = makeStyledButton("导入核心包 (.zip / .obb)",
                Color.parseColor("#E11D74"), Color.parseColor("#F472B6"), Color.WHITE);
        LinearLayout.LayoutParams pickLp = new LinearLayout.LayoutParams(
                ViewGroup.LayoutParams.MATCH_PARENT, ViewGroup.LayoutParams.WRAP_CONTENT);
        pickLp.bottomMargin = dp(8);
        coreCard.addView(btnPickFile, pickLp);
        btnPickFile.setOnClickListener(new View.OnClickListener() {
            @Override
            public void onClick(View v) {
                if (!hasStoragePermission()) {
                    Toast.makeText(SetupActivity.this, "请先授予存储权限", Toast.LENGTH_SHORT).show();
                    requestStoragePermissions();
                    return;
                }
                openFilePicker();
            }
        });

        btnScanDownload = makeStyledButton("扫描 Download 目录",
                Color.parseColor("#1E293B"), Color.parseColor("#38BDF8"), Color.parseColor("#E0F2FE"));
        coreCard.addView(btnScanDownload, new LinearLayout.LayoutParams(
                ViewGroup.LayoutParams.MATCH_PARENT, ViewGroup.LayoutParams.WRAP_CONTENT));
        btnScanDownload.setOnClickListener(new View.OnClickListener() {
            @Override
            public void onClick(View v) {
                if (!hasStoragePermission()) {
                    Toast.makeText(SetupActivity.this, "请先授予存储权限", Toast.LENGTH_SHORT).show();
                    requestStoragePermissions();
                    return;
                }
                scanDownloadAndImport();
            }
        });

        // Card 3: Dedicated PC Game Files Section + Concise Tutorial
        LinearLayout gameCard = makeCard(col);
        makeSectionTitle(gameCard, "3. 游戏本体文件（需自备）");

        tvPcDataStatus = new TextView(this);
        tvPcDataStatus.setTextSize(TypedValue.COMPLEX_UNIT_SP, 14);
        tvPcDataStatus.setPadding(0, dp(2), 0, dp(8));
        gameCard.addView(tvPcDataStatus);

        TextView tvGuide = new TextView(this);
        tvGuide.setText(
                "将 PC 端资源复制或打成 .zip（支持分包）导入，目录示例：\n"
                + "/sdcard/AkariDX/\n"
                + "├── mu3_Data/StreamingAssets/  (必选)\n"
                + "├── option/                    (可选，追加曲包)\n"
                + "└── android_ab_override/       (核心包生成，勿删)"
        );
        tvGuide.setTypeface(Typeface.MONOSPACE);
        tvGuide.setTextColor(Color.parseColor("#CBD5E1"));
        tvGuide.setTextSize(TypedValue.COMPLEX_UNIT_SP, 12f);
        tvGuide.setLineSpacing(dp(3), 1.0f);
        tvGuide.setPadding(dp(12), dp(10), dp(12), dp(10));
        tvGuide.setBackground(roundBox(Color.parseColor("#0B1328"), Color.parseColor("#253960"), 1, 10));
        LinearLayout.LayoutParams guideLp = new LinearLayout.LayoutParams(
                ViewGroup.LayoutParams.MATCH_PARENT, ViewGroup.LayoutParams.WRAP_CONTENT);
        guideLp.bottomMargin = dp(10);
        gameCard.addView(tvGuide, guideLp);

        btnPickGameFile = makeStyledButton("导入游戏文件 (.zip)",
                Color.parseColor("#0284C7"), Color.parseColor("#38BDF8"), Color.WHITE);
        LinearLayout.LayoutParams pickGameLp = new LinearLayout.LayoutParams(
                ViewGroup.LayoutParams.MATCH_PARENT, ViewGroup.LayoutParams.WRAP_CONTENT);
        pickGameLp.bottomMargin = dp(8);
        gameCard.addView(btnPickGameFile, pickGameLp);
        btnPickGameFile.setOnClickListener(new View.OnClickListener() {
            @Override
            public void onClick(View v) {
                if (!hasStoragePermission()) {
                    Toast.makeText(SetupActivity.this, "请先授予存储权限", Toast.LENGTH_SHORT).show();
                    requestStoragePermissions();
                    return;
                }
                openFilePicker();
            }
        });

        btnRefreshStatus = makeStyledButton("刷新检测",
                Color.parseColor("#1E293B"), Color.parseColor("#475569"), Color.parseColor("#CBD5E1"));
        gameCard.addView(btnRefreshStatus, new LinearLayout.LayoutParams(
                ViewGroup.LayoutParams.MATCH_PARENT, ViewGroup.LayoutParams.WRAP_CONTENT));
        btnRefreshStatus.setOnClickListener(new View.OnClickListener() {
            @Override
            public void onClick(View v) {
                refreshStatus();
                Toast.makeText(SetupActivity.this, "已刷新状态", Toast.LENGTH_SHORT).show();
            }
        });

        // Progress Card (hidden until importing)
        progressCard = makeCard(col);
        progressCard.setVisibility(View.GONE);
        tvProgressTitle = makeSectionTitle(progressCard, "正在释放资源...");

        progressBar = new ProgressBar(this, null, android.R.attr.progressBarStyleHorizontal);
        progressBar.setMax(1000);
        progressBar.setProgress(0);
        LinearLayout.LayoutParams pbLp = new LinearLayout.LayoutParams(
                ViewGroup.LayoutParams.MATCH_PARENT, dp(10));
        pbLp.topMargin = dp(4);
        pbLp.bottomMargin = dp(8);
        progressCard.addView(progressBar, pbLp);

        tvProgressDetail = new TextView(this);
        tvProgressDetail.setTextColor(Color.parseColor("#CBD5E1"));
        tvProgressDetail.setTextSize(TypedValue.COMPLEX_UNIT_SP, 12);
        progressCard.addView(tvProgressDetail);

        // Status Log Box (hidden until an import/scan event occurs)
        tvLogBox = new TextView(this);
        tvLogBox.setTextColor(Color.parseColor("#94A3B8"));
        tvLogBox.setTextSize(TypedValue.COMPLEX_UNIT_SP, 12);
        tvLogBox.setPadding(dp(12), dp(10), dp(12), dp(10));
        tvLogBox.setBackground(roundBox(Color.parseColor("#0F172A"), Color.parseColor("#1E293B"), 1, 10));
        tvLogBox.setVisibility(View.GONE);
        LinearLayout.LayoutParams logLp = new LinearLayout.LayoutParams(
                ViewGroup.LayoutParams.MATCH_PARENT, ViewGroup.LayoutParams.WRAP_CONTENT);
        logLp.bottomMargin = dp(14);
        col.addView(tvLogBox, logLp);

        // Launch Button
        btnLaunchGame = makeStyledButton("进入游戏",
                Color.parseColor("#059669"), Color.parseColor("#34D399"), Color.WHITE);
        btnLaunchGame.setTextSize(TypedValue.COMPLEX_UNIT_SP, 16);
        btnLaunchGame.setPadding(dp(16), dp(15), dp(16), dp(15));
        col.addView(btnLaunchGame, new LinearLayout.LayoutParams(
                ViewGroup.LayoutParams.MATCH_PARENT, ViewGroup.LayoutParams.WRAP_CONTENT));
        btnLaunchGame.setOnClickListener(new View.OnClickListener() {
            @Override
            public void onClick(View v) {
                if (!hasStoragePermission()) {
                    Toast.makeText(SetupActivity.this, "请先授予存储权限", Toast.LENGTH_SHORT).show();
                    requestStoragePermissions();
                    return;
                }
                if (!isCoreResourcesReady()) {
                    Toast.makeText(SetupActivity.this, "请先导入核心包", Toast.LENGTH_LONG).show();
                    return;
                }
                launchUnity();
            }
        });

        TextView tvCredit = new TextView(this);
        tvCredit.setText("@Roxycrhhh · B站主页 (675277794) ›");
        tvCredit.setTextColor(Color.parseColor("#38BDF8"));
        tvCredit.setTextSize(TypedValue.COMPLEX_UNIT_SP, 13);
        tvCredit.setGravity(Gravity.CENTER);
        tvCredit.setPadding(0, dp(14), 0, dp(6));
        tvCredit.setOnClickListener(new View.OnClickListener() {
            @Override
            public void onClick(View v) {
                try {
                    startActivity(new Intent(Intent.ACTION_VIEW, Uri.parse("https://space.bilibili.com/675277794")));
                } catch (Throwable ignored) {}
            }
        });
        col.addView(tvCredit, new LinearLayout.LayoutParams(
                ViewGroup.LayoutParams.MATCH_PARENT, ViewGroup.LayoutParams.WRAP_CONTENT));

        setContentView(scroll);
    }

    private void refreshStatus() {
        boolean permOk = hasStoragePermission();
        if (permOk) {
            tvPermStatus.setText("✓ 已授权");
            tvPermStatus.setTextColor(Color.parseColor("#4ADE80"));
            btnGrantPerm.setVisibility(View.GONE);
        } else {
            tvPermStatus.setText("✕ 未授权");
            tvPermStatus.setTextColor(Color.parseColor("#FB7185"));
            btnGrantPerm.setVisibility(View.VISIBLE);
        }

        File obb = getTargetObbFile();
        boolean obbOk = isObbReady();
        if (obbOk) {
            tvObbStatus.setText(String.format(Locale.US, "✓ 核心 OBB (%.2f GB)", obb.length() / (1024.0 * 1024.0 * 1024.0)));
            tvObbStatus.setTextColor(Color.parseColor("#4ADE80"));
        } else {
            tvObbStatus.setText("✕ 未导入核心 OBB");
            tvObbStatus.setTextColor(Color.parseColor("#FB7185"));
        }

        int ovCount = countOverrideFiles();
        boolean iniOk = isIniReady();
        boolean ovOk = ovCount >= MIN_OVERRIDE_FILES && iniOk;
        if (ovOk) {
            tvOverrideStatus.setText("✓ 着色器覆写 (" + ovCount + " 个)");
            tvOverrideStatus.setTextColor(Color.parseColor("#4ADE80"));
        } else {
            tvOverrideStatus.setText("✕ 着色器覆写缺失 (" + ovCount + " 个，ini=" + (iniOk ? "有" : "缺") + ")");
            tvOverrideStatus.setTextColor(Color.parseColor("#FB7185"));
        }

        boolean saOk = isStreamingAssetsReady();
        int optCount = countOptionPacks();
        if (saOk) {
            tvPcDataStatus.setText("✓ 已就绪 (Option 曲包 " + optCount + " 个)");
            tvPcDataStatus.setTextColor(Color.parseColor("#4ADE80"));
        } else {
            tvPcDataStatus.setText("✕ 未检测到游戏文件");
            tvPcDataStatus.setTextColor(Color.parseColor("#FBBF24"));
        }

        boolean canLaunch = permOk && obbOk && ovOk && !isExtracting.get();
        btnLaunchGame.setEnabled(canLaunch);
        btnLaunchGame.setAlpha(canLaunch ? 1.0f : 0.45f);
        btnPickFile.setEnabled(!isExtracting.get());
        btnScanDownload.setEnabled(!isExtracting.get());
        if (btnPickGameFile != null) btnPickGameFile.setEnabled(!isExtracting.get());
        if (btnRefreshStatus != null) btnRefreshStatus.setEnabled(!isExtracting.get());
    }

    private void requestStoragePermissions() {
        if (Build.VERSION.SDK_INT >= 30) {
            try {
                Intent i = new Intent(Settings.ACTION_MANAGE_APP_ALL_FILES_ACCESS_PERMISSION);
                i.setData(Uri.parse("package:" + getPackageName()));
                startActivity(i);
                return;
            } catch (Exception e) {
                try {
                    startActivity(new Intent(Settings.ACTION_MANAGE_ALL_FILES_ACCESS_PERMISSION));
                    return;
                } catch (Exception ignored) { }
            }
        }
        if (Build.VERSION.SDK_INT >= 23) {
            requestPermissions(new String[] {
                    Manifest.permission.READ_EXTERNAL_STORAGE,
                    Manifest.permission.WRITE_EXTERNAL_STORAGE
            }, REQ_LEGACY_PERM);
        }
    }

    @Override
    public void onRequestPermissionsResult(int requestCode, String[] permissions, int[] grantResults) {
        super.onRequestPermissionsResult(requestCode, permissions, grantResults);
        refreshStatus();
    }

    private void openFilePicker() {
        Intent intent = new Intent(Intent.ACTION_OPEN_DOCUMENT);
        intent.addCategory(Intent.CATEGORY_OPENABLE);
        intent.setType("*/*");
        intent.putExtra(Intent.EXTRA_MIME_TYPES, new String[] {
                "application/zip",
                "application/x-zip-compressed",
                "application/octet-stream",
                "*/*"
        });
        try {
            startActivityForResult(intent, REQ_PICK_FILE);
        } catch (Exception e) {
            Intent fallback = new Intent(Intent.ACTION_GET_CONTENT);
            fallback.setType("*/*");
            startActivityForResult(fallback, REQ_PICK_FILE);
        }
    }

    @Override
    protected void onActivityResult(int requestCode, int resultCode, Intent data) {
        super.onActivityResult(requestCode, resultCode, data);
        if (requestCode == REQ_PICK_FILE && resultCode == RESULT_OK && data != null && data.getData() != null) {
            Uri uri = data.getData();
            String name = queryDisplayName(uri);
            long size = queryFileSize(uri);
            startImportFromUri(uri, name, size);
        }
    }

    private void scanDownloadAndImport() {
        File dlDir = Environment.getExternalStoragePublicDirectory(Environment.DIRECTORY_DOWNLOADS);
        File extRoot = Environment.getExternalStorageDirectory();
        boolean needCore = !isCoreResourcesReady();
        File[] candidates = needCore
                ? new File[] {
                        new File(dlDir, "AkariDX_Android_Pack.zip"),
                        new File(extRoot, "AkariDX_Android_Pack.zip"),
                        new File(dlDir, "OngekiDX_Android_Pack.zip"),
                        new File(extRoot, "OngekiDX_Android_Pack.zip"),
                        new File(dlDir, OBB_FILENAME),
                        new File(dlDir, "AkariDX_GameData.zip"),
                        new File(extRoot, "AkariDX_GameData.zip"),
                        new File(dlDir, "OngekiDX_GameData.zip"),
                        new File(extRoot, "OngekiDX_GameData.zip")
                }
                : new File[] {
                        new File(dlDir, "AkariDX_GameData.zip"),
                        new File(extRoot, "AkariDX_GameData.zip"),
                        new File(dlDir, "OngekiDX_GameData.zip"),
                        new File(extRoot, "OngekiDX_GameData.zip"),
                        new File(dlDir, "AkariDX_Android_Pack.zip"),
                        new File(extRoot, "AkariDX_Android_Pack.zip"),
                        new File(dlDir, "OngekiDX_Android_Pack.zip"),
                        new File(extRoot, "OngekiDX_Android_Pack.zip"),
                        new File(dlDir, OBB_FILENAME)
                };
        File found = null;
        for (File c : candidates) {
            if (c.exists() && c.isFile() && c.length() > 1024 * 1024) {
                found = c;
                break;
            }
        }
        if (found == null && dlDir != null && dlDir.exists()) {
            File[] files = dlDir.listFiles();
            if (files != null) {
                for (File f : files) {
                    if (!f.isFile()) continue;
                    String ln = f.getName().toLowerCase(Locale.US);
                    if (((ln.contains("akari") || ln.contains("ongeki")) && ln.endsWith(".zip")) || ln.endsWith(".obb")) {
                        found = f;
                        break;
                    }
                }
            }
        }
        if (found == null) {
            tvLogBox.setVisibility(View.VISIBLE);
            tvLogBox.setText("Download 目录未找到资源包，请手动选择文件。");
            Toast.makeText(this, "Download 目录未发现资源包", Toast.LENGTH_LONG).show();
            return;
        }
        startImportFromFile(found);
    }

    private String queryDisplayName(Uri uri) {
        String name = "resource.zip";
        Cursor c = null;
        try {
            c = getContentResolver().query(uri, new String[] { OpenableColumns.DISPLAY_NAME }, null, null, null);
            if (c != null && c.moveToFirst()) {
                String s = c.getString(0);
                if (s != null && s.length() > 0) name = s;
            }
        } catch (Exception ignored) {
        } finally {
            if (c != null) c.close();
        }
        return name;
    }

    private long queryFileSize(Uri uri) {
        Cursor c = null;
        try {
            c = getContentResolver().query(uri, new String[] { OpenableColumns.SIZE }, null, null, null);
            if (c != null && c.moveToFirst()) {
                return c.getLong(0);
            }
        } catch (Exception ignored) {
        } finally {
            if (c != null) c.close();
        }
        return -1L;
    }

    private void startImportFromFile(final File file) {
        if (!isExtracting.compareAndSet(false, true)) return;
        beginImportUi("正在导入：" + file.getName());
        new Thread(new Runnable() {
            @Override
            public void run() {
                InputStream in = null;
                try {
                    in = new FileInputStream(file);
                    runImportStream(in, file.getName(), file.length());
                } catch (Exception e) {
                    onImportFailed(e);
                } finally {
                    closeQuietly(in);
                }
            }
        }, "OngekiImportThread").start();
    }

    private void startImportFromUri(final Uri uri, final String displayName, final long totalSize) {
        if (!isExtracting.compareAndSet(false, true)) return;
        beginImportUi("正在导入：" + displayName);
        new Thread(new Runnable() {
            @Override
            public void run() {
                InputStream in = null;
                try {
                    in = getContentResolver().openInputStream(uri);
                    if (in == null) throw new IOException("无法打开所选文件");
                    runImportStream(in, displayName, totalSize);
                } catch (Exception e) {
                    onImportFailed(e);
                } finally {
                    closeQuietly(in);
                }
            }
        }, "OngekiImportThread").start();
    }

    private void beginImportUi(final String title) {
        uiHandler.post(new Runnable() {
            @Override
            public void run() {
                getWindow().addFlags(WindowManager.LayoutParams.FLAG_KEEP_SCREEN_ON);
                progressCard.setVisibility(View.VISIBLE);
                tvProgressTitle.setText(title);
                progressBar.setIndeterminate(false);
                progressBar.setProgress(0);
                tvProgressDetail.setText("准备解压...");
                tvLogBox.setVisibility(View.VISIBLE);
                tvLogBox.setText("正在导入，请保持在前台...");
                refreshStatus();
            }
        });
    }

    private void runImportStream(InputStream rawIn, String displayName, long totalBytes) throws IOException {
        String lower = displayName.toLowerCase(Locale.US);
        if (lower.endsWith(".obb")) {
            extractSingleObb(rawIn, totalBytes);
        } else {
            extractZipStream(rawIn, totalBytes);
        }
    }

    private void extractSingleObb(InputStream rawIn, long totalBytes) throws IOException {
        File target = getTargetObbFile();
        File parent = target.getParentFile();
        if (parent != null && !parent.exists()) parent.mkdirs();
        File tmp = new File(parent, OBB_FILENAME + ".tmp");

        byte[] buf = new byte[IO_BUFFER_SIZE];
        long copied = 0;
        long t0 = System.currentTimeMillis();
        long lastUi = 0;

        BufferedInputStream bis = new BufferedInputStream(rawIn, IO_BUFFER_SIZE);
        BufferedOutputStream bos = new BufferedOutputStream(new FileOutputStream(tmp), IO_BUFFER_SIZE);
        try {
            int r;
            while ((r = bis.read(buf)) != -1) {
                bos.write(buf, 0, r);
                copied += r;
                long now = System.currentTimeMillis();
                if (now - lastUi >= 150) {
                    lastUi = now;
                    updateProgressUi(OBB_FILENAME, copied, totalBytes, 1, now - t0);
                }
            }
            bos.flush();
        } finally {
            closeQuietly(bos);
        }

        if (target.exists()) target.delete();
        if (!tmp.renameTo(target)) {
            throw new IOException("无法重命名 OBB 文件到 " + target.getAbsolutePath());
        }
        onImportSuccess(1, copied);
    }

    private void extractZipStream(InputStream rawIn, long totalCompressedBytes) throws IOException {
        CountingInputStream counter = new CountingInputStream(new BufferedInputStream(rawIn, IO_BUFFER_SIZE));
        ZipInputStream zis = new ZipInputStream(counter);
        byte[] buf = new byte[IO_BUFFER_SIZE];
        int extractedFiles = 0;
        long totalExtractedBytes = 0;
        long t0 = System.currentTimeMillis();
        long lastUi = 0;

        try {
            ZipEntry entry;
            while ((entry = zis.getNextEntry()) != null) {
                if (entry.isDirectory()) {
                    zis.closeEntry();
                    continue;
                }
                String entryName = entry.getName().replace('\\', '/');
                while (entryName.startsWith("/")) entryName = entryName.substring(1);

                File dest = mapZipEntryToDestination(entryName);
                if (dest == null) {
                    zis.closeEntry();
                    continue;
                }

                // Preserve existing user config files (never overwrite user server/Aime settings!)
                if (isUserConfigFile(dest) && dest.exists() && dest.length() > 10) {
                    Log.i(TAG, "Preserving existing user config: " + dest.getAbsolutePath());
                    zis.closeEntry();
                    continue;
                }

                File parent = dest.getParentFile();
                if (parent != null && !parent.exists()) {
                    parent.mkdirs();
                }

                // Write large OBB atomically via .tmp so partial extraction can never pass ready check
                boolean isObb = dest.getName().equalsIgnoreCase(OBB_FILENAME);
                File writeTarget = isObb ? new File(parent, OBB_FILENAME + ".tmp") : dest;
                String shortLabel = dest.getName();

                BufferedOutputStream bos = new BufferedOutputStream(new FileOutputStream(writeTarget), IO_BUFFER_SIZE);
                try {
                    int r;
                    while ((r = zis.read(buf)) != -1) {
                        bos.write(buf, 0, r);
                        totalExtractedBytes += r;
                        long now = System.currentTimeMillis();
                        if (now - lastUi >= 150) {
                            lastUi = now;
                            long progressCur = totalCompressedBytes > 0 ? counter.bytesRead : totalExtractedBytes;
                            updateProgressUi(shortLabel, progressCur, totalCompressedBytes, extractedFiles, now - t0);
                        }
                    }
                    bos.flush();
                } finally {
                    closeQuietly(bos);
                }

                if (isObb) {
                    if (dest.exists()) dest.delete();
                    if (!writeTarget.renameTo(dest)) {
                        throw new IOException("无法完成 OBB 写入: " + dest.getAbsolutePath());
                    }
                }

                extractedFiles++;
                zis.closeEntry();
            }
        } finally {
            closeQuietly(zis);
        }

        if (extractedFiles == 0) {
            throw new IOException("压缩包中未识别到可导入的 AkariDX 资源文件（需包含 .obb、AkariDX/、OngekiDX/、StreamingAssets/ 或 option/）。");
        }
        onImportSuccess(extractedFiles, totalExtractedBytes);
    }

    private boolean isUserConfigFile(File f) {
        String n = f.getName().toLowerCase(Locale.US);
        return n.equals("mu3.ini") || n.equals("segatools.ini") || n.equals("aime.txt") || n.equals("ongeki_settings.ini");
    }

    /**
     * Maps any common archive layout into the exact Android target location:
     * - *.obb or Android/obb/com.OngekiDX/main.1.com.OngekiDX.obb -> getObbDir()/main.1.com.OngekiDX.obb
     * - [prefix/]OngekiDX/... -> /sdcard/OngekiDX/...
     * - [prefix/]android_ab_override/... -> /sdcard/OngekiDX/android_ab_override/...
     * - [prefix/]mu3_Data/StreamingAssets/... -> /sdcard/OngekiDX/mu3_Data/StreamingAssets/...
     * - [prefix/]StreamingAssets/... -> /sdcard/OngekiDX/mu3_Data/StreamingAssets/...
     * - [prefix/]option/... -> /sdcard/OngekiDX/option/...
     * - A001/... ~ A999/... -> /sdcard/OngekiDX/option/A001/...
     * - data_cache.bin / data_fumen_analysis_cache.bin / mu3.ini / segatools.ini -> /sdcard/OngekiDX/...
     */
    private File mapZipEntryToDestination(String entryName) {
        if (entryName.contains("..")) return null;
        String lower = entryName.toLowerCase(Locale.US);

        // Skip helper/doc files and nested APKs
        if (lower.endsWith(".apk") || lower.endsWith(".md") || lower.endsWith("安装使用说明.txt")
                || lower.startsWith("__macosx/") || lower.endsWith("/.ds_store")) {
            return null;
        }

        // 1. OBB anywhere in the archive
        if (lower.endsWith(".obb")) {
            return getTargetObbFile();
        }

        File root = getGameRootDir();

        // 2. [optional top folder]/AkariDX/<rest> or OngekiDX/<rest>
        int idxAkari = indexOfSegment(lower, "akaridx");
        if (idxAkari >= 0) {
            String rel = entryName.substring(idxAkari + "akaridx/".length());
            if (rel.length() > 0) return new File(root, rel);
        }
        int idxOngeki = indexOfSegment(lower, "ongekiDx".toLowerCase(Locale.US));
        if (idxOngeki >= 0) {
            String rel = entryName.substring(idxOngeki + "ongekiDX/".length());
            if (rel.length() > 0) return new File(root, rel);
        }

        // 3. android_ab_override/<rest>
        int idxOv = indexOfSegment(lower, "android_ab_override");
        if (idxOv >= 0) {
            return new File(root, entryName.substring(idxOv));
        }

        // 4. mu3_Data/StreamingAssets/<rest>
        int idxMu3 = indexOfSegment(lower, "mu3_data");
        if (idxMu3 >= 0) {
            return new File(root, entryName.substring(idxMu3));
        }

        // 5. StreamingAssets/<rest>
        int idxSa = indexOfSegment(lower, "streamingassets");
        if (idxSa >= 0) {
            return new File(root, "mu3_Data/" + entryName.substring(idxSa));
        }

        // 6. option/<rest>
        int idxOpt = indexOfSegment(lower, "option");
        if (idxOpt >= 0) {
            return new File(root, entryName.substring(idxOpt));
        }

        // 7. Bare option pack folder at root (e.g. A001/..., A900/...)
        int slash = entryName.indexOf('/');
        if (slash == 4 && (entryName.charAt(0) == 'A' || entryName.charAt(0) == 'a')
                && Character.isDigit(entryName.charAt(1))
                && Character.isDigit(entryName.charAt(2))
                && Character.isDigit(entryName.charAt(3))) {
            return new File(root, "option/" + entryName);
        }

        // 8. Known root files
        String leaf = slash >= 0 ? entryName.substring(entryName.lastIndexOf('/') + 1) : entryName;
        String leafLower = leaf.toLowerCase(Locale.US);
        if (leafLower.equals("mu3.ini") || leafLower.equals("segatools.ini")
                || leafLower.equals("data_cache.bin") || leafLower.equals("data_fumen_analysis_cache.bin")) {
            return new File(root, leaf);
        }
        if (leafLower.equals("aime.txt")) {
            return new File(root, "DEVICE/aime.txt");
        }

        return null;
    }

    private int indexOfSegment(String lowerPath, String seg) {
        if (lowerPath.startsWith(seg + "/")) return 0;
        int i = lowerPath.indexOf("/" + seg + "/");
        return i >= 0 ? i + 1 : -1;
    }

    private void updateProgressUi(final String currentFile, final long curBytes, final long totalBytes,
                                  final int fileCount, final long elapsedMs) {
        uiHandler.post(new Runnable() {
            @Override
            public void run() {
                double mbCur = curBytes / (1024.0 * 1024.0);
                double speed = elapsedMs > 200 ? (mbCur / (elapsedMs / 1000.0)) : 0.0;
                if (totalBytes > 0) {
                    int permille = (int) Math.min(1000L, (curBytes * 1000L) / totalBytes);
                    progressBar.setIndeterminate(false);
                    progressBar.setProgress(permille);
                    double mbTotal = totalBytes / (1024.0 * 1024.0);
                    tvProgressDetail.setText(String.format(Locale.US,
                            "当前: %s\n进度: %.1f%% (%.1f / %.1f MB) · %.1f MB/s · 已释放 %d 个文件",
                            currentFile, permille / 10.0, mbCur, mbTotal, speed, fileCount));
                } else {
                    progressBar.setIndeterminate(true);
                    tvProgressDetail.setText(String.format(Locale.US,
                            "当前: %s\n已读取: %.1f MB · %.1f MB/s · 已释放 %d 个文件",
                            currentFile, mbCur, speed, fileCount));
                }
            }
        });
    }

    private void onImportSuccess(final int fileCount, final long totalBytes) {
        isExtracting.set(false);
        uiHandler.post(new Runnable() {
            @Override
            public void run() {
                getWindow().clearFlags(WindowManager.LayoutParams.FLAG_KEEP_SCREEN_ON);
                progressBar.setIndeterminate(false);
                progressBar.setProgress(1000);
                String summary = String.format(Locale.US,
                        "✓ 导入成功！共释放 %d 个文件 (%.2f GB)。",
                        fileCount, totalBytes / (1024.0 * 1024.0 * 1024.0));
                tvProgressTitle.setText("资源释放完成");
                tvProgressDetail.setText(summary);
                refreshStatus();

                tvLogBox.setVisibility(View.VISIBLE);
                if (isCoreResourcesReady() && isStreamingAssetsReady() && !forceSetup) {
                    tvLogBox.setText(summary + " 正在进入游戏...");
                    Toast.makeText(SetupActivity.this, "导入完成，正在进入游戏...", Toast.LENGTH_SHORT).show();
                    uiHandler.postDelayed(new Runnable() {
                        @Override
                        public void run() {
                            if (!isFinishing()) launchUnity();
                        }
                    }, 1000);
                } else if (isCoreResourcesReady()) {
                    tvLogBox.setText(summary + " 核心包已就绪，请导入游戏本体文件或直接进入游戏。");
                    Toast.makeText(SetupActivity.this, "导入完成", Toast.LENGTH_LONG).show();
                } else {
                    tvLogBox.setText(summary + " 请继续导入缺失项。");
                }
            }
        });
    }

    private void onImportFailed(final Exception e) {
        isExtracting.set(false);
        Log.e(TAG, "Import failed", e);
        uiHandler.post(new Runnable() {
            @Override
            public void run() {
                getWindow().clearFlags(WindowManager.LayoutParams.FLAG_KEEP_SCREEN_ON);
                tvProgressTitle.setText("导入失败");
                tvProgressDetail.setText("错误: " + e.getMessage());
                tvLogBox.setVisibility(View.VISIBLE);
                tvLogBox.setText("导入失败：" + e.getMessage());
                Toast.makeText(SetupActivity.this, "导入失败: " + e.getMessage(), Toast.LENGTH_LONG).show();
                refreshStatus();
            }
        });
    }

    private static void closeQuietly(java.io.Closeable c) {
        if (c != null) {
            try { c.close(); } catch (Exception ignored) { }
        }
    }

    private static final class CountingInputStream extends FilterInputStream {
        long bytesRead = 0;

        CountingInputStream(InputStream in) {
            super(in);
        }

        @Override
        public int read() throws IOException {
            int b = super.read();
            if (b != -1) bytesRead++;
            return b;
        }

        @Override
        public int read(byte[] b, int off, int len) throws IOException {
            int r = super.read(b, off, len);
            if (r > 0) bytesRead += r;
            return r;
        }
    }
}
