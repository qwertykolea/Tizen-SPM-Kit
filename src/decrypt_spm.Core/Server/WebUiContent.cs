using System;
using System.IO;
using System.IO.Compression;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using System.Threading;

namespace decrypt_spm.Core.Server
{
    public static class WebUiContent
    {
        private sealed class StaticAsset
        {
            public byte[] Utf8 { get; }
            public byte[] Gzip { get; }
            public string HexHash { get; }
            public string ETagIdentity { get; }
            public string ETagGzip { get; }

            public StaticAsset(string text)
            {
                Utf8 = Encoding.UTF8.GetBytes(text);
                using (var ms = new MemoryStream())
                {
                    using (var gz = new GZipStream(ms, CompressionLevel.Optimal, leaveOpen: true))
                    {
                        gz.Write(Utf8, 0, Utf8.Length);
                    }
                    Gzip = ms.ToArray();
                }

                using (var sha = SHA256.Create())
                {
                    byte[] hash = sha.ComputeHash(Utf8);
                    var sb = new StringBuilder(16);
                    for (int i = 0; i < 8; i++) sb.AppendFormat("{0:x2}", hash[i]);
                    HexHash = sb.ToString();
                }
                ETagIdentity = $"\"{HexHash}\"";
                ETagGzip = $"\"{HexHash}-gzip\"";
            }
        }

        private sealed class WebUiBundle
        {
            public StaticAsset Html { get; }
            public StaticAsset Css { get; }
            public StaticAsset Js { get; }

            public WebUiBundle(StaticAsset html, StaticAsset css, StaticAsset js)
            {
                Html = html;
                Css = css;
                Js = js;
            }
        }

        private static readonly Lazy<WebUiBundle> Assets =
            new Lazy<WebUiBundle>(LoadAssets, LazyThreadSafetyMode.ExecutionAndPublication);

        public static byte[] GetUtf8Bytes() => Assets.Value.Html.Utf8;
        public static byte[] GetGzipBytes() => Assets.Value.Html.Gzip;
        public static string GetETag(bool gzip) => gzip ? Assets.Value.Html.ETagGzip : Assets.Value.Html.ETagIdentity;

        public static byte[] GetCssBytes(bool gzip) => gzip ? Assets.Value.Css.Gzip : Assets.Value.Css.Utf8;
        public static string GetCssETag(bool gzip) => gzip ? Assets.Value.Css.ETagGzip : Assets.Value.Css.ETagIdentity;

        public static byte[] GetJsBytes(bool gzip) => gzip ? Assets.Value.Js.Gzip : Assets.Value.Js.Utf8;
        public static string GetJsETag(bool gzip) => gzip ? Assets.Value.Js.ETagGzip : Assets.Value.Js.ETagIdentity;

        private static string? ReadEmbeddedResource(Assembly assembly, string resourceName)
        {
            using var stream = assembly.GetManifestResourceStream(resourceName);
            if (stream == null) return null;
            using var reader = new StreamReader(stream, Encoding.UTF8);
            return reader.ReadToEnd();
        }

        private static readonly string[] JsAssetNames =
        {
            "decrypt_spm.Core.Web.js.state.js",
            "decrypt_spm.Core.Web.js.logs.js",
            "decrypt_spm.Core.Web.js.diagnostics.js",
            "decrypt_spm.Core.Web.js.decrypt.js",
            "decrypt_spm.Core.Web.js.storage.js"
        };

        private static WebUiBundle LoadAssets()
        {
            var assembly = typeof(WebUiContent).Assembly;
            string css = ReadEmbeddedResource(assembly, "decrypt_spm.Core.Web.app.css") ?? string.Empty;
            var jsBuilder = new StringBuilder();
            foreach (var name in JsAssetNames)
            {
                string? part = ReadEmbeddedResource(assembly, name);
                if (!string.IsNullOrEmpty(part))
                {
                    if (jsBuilder.Length > 0) jsBuilder.Append('\n');
                    jsBuilder.Append(part);
                }
            }

            var cssAsset = new StaticAsset(css);
            var jsAsset = new StaticAsset(jsBuilder.ToString());

            string? template = ReadEmbeddedResource(assembly, "decrypt_spm.Core.Web.index.html");
            string html = template != null
                ? template.Replace("__CSS_VER__", cssAsset.HexHash).Replace("__JS_VER__", jsAsset.HexHash)
                : "<!DOCTYPE html><html><body><h1>Tizen SPM Kit</h1><p>Embedded resource not found.</p></body></html>";

            return new WebUiBundle(new StaticAsset(html), cssAsset, jsAsset);
        }
    }
}
