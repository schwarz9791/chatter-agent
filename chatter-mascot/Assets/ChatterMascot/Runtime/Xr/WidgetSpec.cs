using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using ChatterMascot.Ui;
using ChatterMascot.Vrm;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace ChatterMascot.Xr
{
    public enum WidgetType
    {
        Clock,
        Battery,
        Model,
    }

    /// <summary>
    /// ウィジェット 1 つの定義（1 フォルダの <c>widget.json</c>）と、定義を探す順。<b>純粋。</b>
    /// フォルダ名が id になる。
    /// </summary>
    public sealed class WidgetSpec
    {
        public const string FolderName = "widgets";
        public const string JsonFile = "widget.json";
        public const string ModelFile = "model.glb";

        /// <summary>
        /// 同梱（<c>StreamingAssets/widgets/</c>）のウィジェット。表示順。
        /// ★ Android は APK 内を列挙できないので、固定リストで持つ（<c>AssetPath.BundledMotions</c> と同じ理由）。
        /// </summary>
        public static readonly IReadOnlyList<string> Bundled = new[] { "clock", "battery", "chair" };

        private static readonly Regex ValidId = new Regex(@"^[A-Za-z0-9][A-Za-z0-9._-]{0,127}\z");

        private readonly string _nameJa;
        private readonly string _nameEn;

        public string Id { get; }
        public WidgetType Type { get; }

        /// <summary>モデルの縮尺の基準（m）。この身長のキャラに原寸で合う。</summary>
        public float? FitHeight { get; }

        /// <summary>置いた面から浮かせる高さ（m）。モデルでは原寸での値で、縮尺と一緒に伸び縮みする。</summary>
        public float Hover { get; }

        /// <summary>キャラクターの頭に乗せられるか。</summary>
        public bool OnHead { get; }

        /// <summary>このウィジェットのファイルを探すフォルダ。試す順。</summary>
        public IReadOnlyList<string> Folders { get; }

        private WidgetSpec(string id, WidgetType type, float? fitHeight, float hover, bool onHead, IReadOnlyList<string> folders, string nameJa, string nameEn)
        {
            Id = id;
            Type = type;
            FitHeight = fitHeight;
            Hover = hover;
            OnHead = onHead;
            Folders = folders;
            _nameJa = nameJa;
            _nameEn = nameEn;
        }

        /// <summary>画面の言語の名前。無ければもう片方、どちらも無ければ id。</summary>
        public string Name(UiText text)
        {
            var japanese = ReferenceEquals(text, UiText.Ja);
            var first = japanese ? _nameJa : _nameEn;
            var second = japanese ? _nameEn : _nameJa;
            return !string.IsNullOrEmpty(first) ? first : !string.IsNullOrEmpty(second) ? second : Id;
        }

        /// <summary>解釈できなければ false と理由。知らないキーは無視する。</summary>
        public static bool TryParse(string id, IReadOnlyList<string> folders, string json, out WidgetSpec spec, out string error)
        {
            spec = null;
            JObject root;
            try
            {
                root = JToken.Parse((json ?? "").TrimStart('\uFEFF')) as JObject;
            }
            catch (JsonException e)
            {
                error = "invalid JSON: " + e.Message;
                return false;
            }
            if (root == null)
            {
                error = "the root is not an object";
                return false;
            }

            WidgetType type;
            switch (StringOf(root["type"]))
            {
                case "clock": type = WidgetType.Clock; break;
                case "battery": type = WidgetType.Battery; break;
                case "model": type = WidgetType.Model; break;
                default:
                    error = "\"type\" is missing or unknown";
                    return false;
            }

            if (!TryNumber(root["fitHeight"], out var fitHeight) || fitHeight <= 0f)
            {
                error = "\"fitHeight\" is not a positive number";
                return false;
            }
            if (!TryNumber(root["hover"], out var hover) || hover < 0f)
            {
                error = "\"hover\" is not zero or a positive number";
                return false;
            }

            var onHead = root["onHead"];
            if (onHead != null && onHead.Type != JTokenType.Boolean)
            {
                error = "\"onHead\" is not true or false";
                return false;
            }

            var name = root["name"];
            var localized = name as JObject;
            var single = StringOf(name);
            spec = new WidgetSpec(
                id, type, fitHeight, hover ?? 0f, onHead != null && (bool)onHead, folders,
                localized != null ? StringOf(localized["ja"]) : single,
                localized != null ? StringOf(localized["en"]) : single);
            error = null;
            return true;
        }

        /// <summary>
        /// 表示順の候補。並びは同梱の順、その後に手置きだけのもの。<c>Folders</c> は試す順（手置き → 同梱）で、
        /// ファイルごとに、読めて解釈できた最初のものを採る。id に使えない名前は飛ばす。
        /// </summary>
        public static IReadOnlyList<(string Id, IReadOnlyList<string> Folders)> Candidates(
            IEnumerable<string> userNames, string persistentDataPath, string streamingAssetsPath)
        {
            var user = new HashSet<string>(userNames.Where(n => ValidId.IsMatch(n)), StringComparer.Ordinal);
            var ids = Bundled.Concat(user.Except(Bundled).OrderBy(n => n, StringComparer.Ordinal));

            var result = new List<(string, IReadOnlyList<string>)>();
            foreach (var id in ids)
            {
                var folders = new List<string>(2);
                if (user.Contains(id)) Add(folders, persistentDataPath, id);
                if (Bundled.Contains(id)) Add(folders, streamingAssetsPath, id);
                result.Add((id, folders));
            }
            return result;
        }

        private static void Add(List<string> folders, string root, string id)
        {
            var folder = AssetPath.Join(AssetPath.Join(root, FolderName), id);
            if (folder != null) folders.Add(folder);
        }

        /// <summary>無ければ true で null。有限の数でなければ false。</summary>
        private static bool TryNumber(JToken token, out float? value)
        {
            value = null;
            if (token == null) return true;
            if (token.Type != JTokenType.Float && token.Type != JTokenType.Integer) return false;
            value = (float)token;
            return float.IsFinite(value.Value);
        }

        private static string StringOf(JToken token) => token != null && token.Type == JTokenType.String ? (string)token : null;
    }
}
