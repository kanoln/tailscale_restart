package io.github.kanoln.reconnect;

import android.app.Activity;
import android.content.Intent;
import android.net.*;
import android.os.Bundle;
import android.view.ViewGroup;
import android.webkit.*;
import com.google.zxing.integration.android.IntentIntegrator;
import com.google.zxing.integration.android.IntentResult;
import org.json.JSONObject;
import java.io.*;
import java.net.URL;
import java.nio.charset.StandardCharsets;
import java.util.concurrent.*;
import javax.net.ssl.HttpsURLConnection;

public final class MainActivity extends Activity {
    private static final String BASE = "https://appassets.androidplatform.net/";
    private final ExecutorService pool = Executors.newFixedThreadPool(6);
    private WebView web;

    @Override public void onCreate(Bundle state) {
        super.onCreate(state);
        web = new WebView(this);
        setContentView(web);
        web.setOnApplyWindowInsetsListener((v, insets) -> {
            v.setPadding(insets.getSystemWindowInsetLeft(), insets.getSystemWindowInsetTop(),
                insets.getSystemWindowInsetRight(), insets.getSystemWindowInsetBottom());
            return insets.consumeSystemWindowInsets();
        });
        web.getSettings().setAllowFileAccess(false);
        web.getSettings().setAllowContentAccess(false);
        web.getSettings().setDomStorageEnabled(true);
        web.getSettings().setJavaScriptEnabled(true);
        web.setWebChromeClient(new WebChromeClient());
        web.setWebViewClient(new WebViewClient() {
            @Override public boolean shouldOverrideUrlLoading(WebView view, WebResourceRequest request) {
                return true;
            }
            @Override public WebResourceResponse shouldInterceptRequest(WebView view, WebResourceRequest request) {
                String url = request.getUrl().toString();
                if (url.startsWith(BASE)) {
                    String path = url.substring(BASE.length());
                    if (path.matches("index\\.html|controller\\.(css|js)|shared/logs\\.(css|js)")) {
                        String mime = path.endsWith("css") ? "text/css" : path.endsWith("js") ? "text/javascript" : "text/html";
                        try {
                            return new WebResourceResponse(mime, "UTF-8", getAssets().open(path.replace("shared/", "")));
                        } catch (IOException ignored) {}
                    }
                }
                return new WebResourceResponse("text/plain", "UTF-8", null);
            }
        });
        web.addJavascriptInterface(new Bridge(), "ReconnectNative");
        web.loadUrl(BASE + "index.html");
    }

    private void send(String code) {
        runOnUiThread(() -> { if (!isDestroyed()) web.evaluateJavascript(code, null); });
    }

    private final class Bridge {
        @JavascriptInterface public void scan() {
            runOnUiThread(() -> new IntentIntegrator(MainActivity.this)
                .setDesiredBarcodeFormats(IntentIntegrator.QR_CODE).setPrompt("扫描被控端的管理地址")
                .setBeepEnabled(false).setOrientationLocked(false).initiateScan());
        }
        @JavascriptInterface public void request(int id, String raw) {
            pool.execute(() -> {
                try {
                    JSONObject result = call(new JSONObject(raw));
                    send("window.receive(" + id + "," + JSONObject.quote(result.toString()) + ")");
                } catch (Exception e) { send("window.receive(" + id + ",null)"); }
            });
        }
    }

    private JSONObject call(JSONObject req) throws Exception {
        String op = req.getString("op");
        if (op.equals("local")) {
            ConnectivityManager cm = getSystemService(ConnectivityManager.class);
            NetworkCapabilities caps = cm.getNetworkCapabilities(cm.getActiveNetwork());
            boolean vpn = caps != null && caps.hasTransport(NetworkCapabilities.TRANSPORT_VPN);
            if (!vpn) for (Network network : cm.getAllNetworks()) {
                NetworkCapabilities other = cm.getNetworkCapabilities(network);
                if (other != null && other.hasTransport(NetworkCapabilities.TRANSPORT_VPN)) vpn = true;
            }
            return new JSONObject().put("network", caps != null).put("vpn", vpn);
        }
        String base = req.getString("url");
        if (!base.matches("https://[a-z0-9-]+\\.[a-z0-9-]+\\.ts\\.net(:[1-9][0-9]{0,4})?")
                || new URL(base).getPort() > 65535) throw new IOException();
        String route;
        switch (op) {
            case "discovery":
                int port = req.getInt("port");
                if (port < 1 || port > 65535) throw new IOException();
                route = "discovery?port=" + port;
                break;
            case "logs":
                Uri.Builder filters = new Uri.Builder().path("logs");
                for (String field : new String[]{"date","type"})
                    if (!req.optString(field).isEmpty()) filters.appendQueryParameter(field, req.getString(field));
                route = filters.build().toString();
                break;
            case "status": route = "status"; break;
            case "rename": route = "device-name"; break;
            case "restart":
                String id = req.getString("id");
                if (!req.optBoolean("confirm") || !id.matches("[A-Za-z0-9_-]{1,48}")) throw new IOException();
                route = "targets/" + id + "/restart";
                break;
            default: throw new IOException();
        }
        HttpsURLConnection c = (HttpsURLConnection) new URL(base + "/api/" + route).openConnection();
        try {
            c.setInstanceFollowRedirects(false);
            c.setUseCaches(false);
            int timeout = Math.min(30, Math.max(2,req.optInt("timeout",5))) * 1000;
            c.setConnectTimeout(timeout);
            c.setReadTimeout(op.equals("restart") ? 180000 : timeout);
            if (!req.optString("key").isEmpty()) c.setRequestProperty("Authorization", "Bearer " + req.getString("key"));
            if (op.equals("restart")) {
                c.setRequestMethod("POST");
                c.setRequestProperty("X-Reconnect-Action", "confirm");
                c.setFixedLengthStreamingMode(0);
                c.setDoOutput(true);
                c.getOutputStream().close();
            } else if (op.equals("rename")) {
                c.setRequestMethod("PUT");
                c.setDoOutput(true);
                c.setRequestProperty("Content-Type", "application/json");
                byte[] data = new JSONObject().put("deviceName", req.getString("name")).toString().getBytes(StandardCharsets.UTF_8);
                c.setFixedLengthStreamingMode(data.length);
                try (OutputStream out = c.getOutputStream()) { out.write(data); }
            }
            int status = c.getResponseCode();
            String body = "{}";
            if (c.getContentType() != null && c.getContentType().startsWith("application/json")) {
                try (InputStream in = status < 400 ? c.getInputStream() : c.getErrorStream()) {
                    if (in != null) {
                        ByteArrayOutputStream out = new ByteArrayOutputStream();
                        byte[] buf = new byte[8192];
                        int n;
                        while ((n = in.read(buf)) != -1) {
                            if (out.size() + n > 1048576) throw new IOException();
                            out.write(buf,0,n);
                        }
                        body = out.toString("UTF-8");
                    }
                }
            }
            return new JSONObject().put("status",status).put("body",body);
        } finally { c.disconnect(); }
    }

    @Override protected void onActivityResult(int code, int result, Intent intent) {
        IntentResult qr = IntentIntegrator.parseActivityResult(code, result, intent);
        if (qr != null) {
            if (qr.getContents() != null) send("window.scanned(" + JSONObject.quote(qr.getContents()) + ")");
        } else super.onActivityResult(code, result, intent);
    }
    @Override protected void onPause() {
        web.evaluateJavascript("window.setPaused?.(true)", null);
        web.onPause();
        super.onPause();
    }
    @Override protected void onResume() {
        super.onResume();
        web.onResume();
        web.evaluateJavascript("window.setPaused?.(false)", null);
    }
    @Override public void onBackPressed() {
        web.evaluateJavascript("(() => { const d=document.querySelector('dialog[open]'); if(!d)return false; d.close(); return true })()",
            handled -> { if (!"true".equals(handled)) finish(); });
    }
    @Override protected void onDestroy() {
        pool.shutdownNow();
        ((ViewGroup)web.getParent()).removeView(web);
        web.destroy();
        super.onDestroy();
    }
}
