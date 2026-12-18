using System;
using System.Globalization;
using System.IO;
using System.Text.RegularExpressions;
using ChatterMascot.Net;
using ChatterMascot.Ui;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace ChatterMascot.Settings
{
    /// <summary>
    /// <see cref="MascotSettings"/> の読み書き。<b>core の <c>createConfigStore</c> と同じ作法</b>:
    /// 壊れた JSON は<b>全体を読み飛ばす</b>（呼び出し側が直前値を維持する）、
    /// 未知キーは<b>警告して無視</b>、不正値は<b>そのキーだけ既定に倒す</b>。
    ///
    /// ★ <b>throw しない。</b> 設定ファイルが1文字壊れただけでマスコットが出ないのは
    ///   割に合わない（<c>WindowStateJson</c> と同じ判断）。
    ///
    /// ★ <b>読み取りは「値を1つずつ差し替える」形にしてある。</b> #75 の頃は
    ///   <c>ref</c> 引数を積んでいたが、#76 で項目が9つに増えたので
    ///   <see cref="MascotSettings"/> を返す形に変えた。項目を足すときに
    ///   引数リストを全経路で直す必要が無くなる。
    /// </summary>
    public static class SettingsJson
    {
        /// <summary>
        /// 書式のバージョン。★ <b>キーが増えるだけなら上げない</b>
        /// —— 上げると既存ユーザーの設定が1回リセットされる。#76 で6つ増えたが**上げていない**。
        /// </summary>
        public const int CurrentVersion = 1;

        public static string Write(MascotSettings settings)
        {
            var root = new JObject
            {
                ["version"] = CurrentVersion,
                ["audio"] = new JObject
                {
                    ["mute"] = settings.Muted,
                    // ★ 刻みに丸めてから書くこと。スライダー由来の 0.7000000119 を
                    //   そのまま残すと、次に開いたときハンドルが刻みに乗らない位置から始まる
                    ["volume"] = Round(settings.Volume, SettingsMapping.VolumeStep),
                },
                ["character"] = new JObject
                {
                    ["scale"] = Round(settings.Scale, SettingsMapping.ScaleStep),
                    ["idleMotion"] = settings.IdleMotion,
                    ["cursorGaze"] = settings.CursorGaze,
                    ["blink"] = settings.Blink,
                    ["vrm"] = settings.VrmFileName ?? "",
                    // ★ デスクトップの設定パネルは書かないが、往復で落とさないよう含めておく
                    //   （→ connection と同じ扱い）
                    ["walk"] = settings.Walk,
                },
                // ★ 書くのはデスクトップの設定パネルだけ（→ MascotSettings.FrameRate の doc）。
                //   settings.json は Android とファイルを共有するが、Android はこの値を
                //   反映しない（→ SettingsMapping.AppliesFrameRate）ので、キーの置き場所はここでよい
                ["display"] = new JObject
                {
                    ["frameRate"] = settings.FrameRate,
                },
                // ★ 空文字は「未指定」（→ MascotSettings.ServerUrl / Token の doc）。デスクトップの
                //   設定パネルは connection を書かないが、ここに含めておけば保存のたびに落ちない
                ["connection"] = new JObject
                {
                    ["mode"] = settings.Mode ?? SettingsMapping.ModeLan,
                    ["serverUrl"] = settings.ServerUrl ?? "",
                    ["token"] = settings.Token ?? "",
                    ["customToken"] = settings.CustomToken ?? "",
                    ["tailscaleUrl"] = settings.TailscaleUrl ?? "",
                    ["assetSync"] = settings.AssetSync ?? SettingsMapping.DefaultAssetSync,
                },
            };

            // ★ デスクトップの設定パネルは書かないが、往復で落とさないよう含めておく
            //   （→ connection と同じ扱い）
            var xr = new JObject
            {
                ["height"] = settings.XrHeight,
                ["distance"] = settings.XrDistance,
                ["azimuth"] = settings.XrAzimuth,
                ["feetBelowEye"] = settings.XrFeetBelowEye,
                ["normalDimming"] = Round(settings.XrDimming, SettingsMapping.XrDimmingStep),
                ["showPlanes"] = settings.XrShowPlanes,
                ["planeOffset"] = Round(settings.XrPlaneOffset, SettingsMapping.XrPlaneOffsetStep),
                ["handControl"] = settings.XrHandControl,
                ["screenScale"] = Round(settings.XrScreenScale, SettingsMapping.XrScreenScaleStep),
            };
            // ★ 未換算の倍率（古い書式の xr.scale）が残っている間は書き戻す。
            //   height が確定した（= 0 に戻った）ら書かない——両方書き続けると、
            //   手で height を直しても scale が優先されるように見えかねない
            if (settings.XrLegacyScale != 0f) xr["scale"] = settings.XrLegacyScale;
            root["xr"] = xr;

            return root.ToString(Formatting.Indented) + "\n";
        }

        /// <summary>
        /// 読めたら true。<paramref name="error"/> が非 null なら<b>ファイル全体が読めなかった</b>
        /// （呼び出し側は直前値を維持すること）。キー単位の問題は
        /// <paramref name="warn"/> へ流し、そのキーだけ既定に倒す。
        /// </summary>
        public static bool TryParse(
            string raw, out MascotSettings settings, out string error, Action<string> warn)
        {
            settings = MascotSettings.Defaults;
            error = null;

            if (string.IsNullOrWhiteSpace(raw))
            {
                error = "content is empty";
                return false;
            }

            JObject root;
            try
            {
                using (var reader = new JsonTextReader(new StringReader(raw)))
                {
                    reader.DateParseHandling = DateParseHandling.None;
                    root = JToken.Load(reader) as JObject;
                }
            }
            catch (Exception e)
            {
                error = "malformed JSON: " + e.Message;
                return false;
            }

            if (root == null)
            {
                error = "top level is not an object";
                return false;
            }

            var version = root["version"];
            if (version != null && version.Type == JTokenType.Integer)
            {
                if (!TryValue<int>(version, out var value))
                {
                    error = $"version is {version} (supported: {CurrentVersion})";
                    return false;
                }
                if (value != CurrentVersion)
                {
                    error = $"version is {value.ToString(CultureInfo.InvariantCulture)}" +
                            $" (supported: {CurrentVersion})";
                    return false;
                }
            }

            var result = MascotSettings.Defaults;

            foreach (var property in root)
            {
                switch (property.Key)
                {
                    case "version":
                        break;

                    case "audio":
                        result = ReadAudio(property.Value, result, warn);
                        break;

                    case "ui":
                        result = ReadUi(property.Value, result, warn);
                        break;

                    case "character":
                        result = ReadCharacter(property.Value, result, warn);
                        break;

                    case "display":
                        result = ReadDisplay(property.Value, result, warn);
                        break;

                    case "connection":
                        result = ReadConnection(property.Value, result, warn);
                        break;

                    case "xr":
                        result = ReadXr(property.Value, result, warn);
                        break;

                    default:
                        // ★ 知らないキーは無視する（throw も既定へのリセットもしない）。
                        //   新しい版が書いた設定を古い版が読むことは普通に起きる
                        Warn(warn, $"Ignoring unknown key \"{property.Key}\"");
                        break;
                }
            }

            settings = result;
            return true;
        }

        private static MascotSettings ReadAudio(JToken raw, MascotSettings settings, Action<string> warn)
        {
            var audio = raw as JObject;
            if (audio == null)
            {
                Warn(warn, $"audio is not an object ({Describe(raw)}); using defaults");
                return settings;
            }

            foreach (var property in audio)
            {
                switch (property.Key)
                {
                    case "mute":
                        settings = settings.WithMuted(
                            ReadBool(property.Value, "audio.mute", settings.Muted, warn));
                        break;

                    // ★ ショートカットは ChatterAgent が持つ。マスコットは使わないので警告せずに読み飛ばす
                    case "muteHotKey":
                        break;

                    case "volume":
                        settings = settings.WithVolume(ReadNumber(
                            property.Value, "audio.volume", settings.Volume,
                            SettingsMapping.VolumeMin, SettingsMapping.VolumeMax, SettingsMapping.VolumeStep, warn));
                        break;

                    default:
                        Warn(warn, $"Ignoring unknown key \"audio.{property.Key}\"");
                        break;
                }
            }
            return settings;
        }

        private static MascotSettings ReadUi(JToken raw, MascotSettings settings, Action<string> warn)
        {
            var ui = raw as JObject;
            if (ui == null)
            {
                Warn(warn, $"ui is not an object ({Describe(raw)}); using defaults");
                return settings;
            }

            foreach (var property in ui)
            {
                switch (property.Key)
                {
                    // ★ ショートカットは ChatterAgent が持つ。マスコットは使わないので警告せずに読み飛ばす
                    case "hideHotKey":
                        break;

                    default:
                        Warn(warn, $"Ignoring unknown key \"ui.{property.Key}\"");
                        break;
                }
            }
            return settings;
        }

        private static MascotSettings ReadCharacter(JToken raw, MascotSettings settings, Action<string> warn)
        {
            var character = raw as JObject;
            if (character == null)
            {
                Warn(warn, $"character is not an object ({Describe(raw)}); using defaults");
                return settings;
            }

            foreach (var property in character)
            {
                switch (property.Key)
                {
                    case "idleMotion":
                        settings = settings.WithIdleMotion(
                            ReadBool(property.Value, "character.idleMotion", settings.IdleMotion, warn));
                        break;

                    case "cursorGaze":
                        settings = settings.WithCursorGaze(
                            ReadBool(property.Value, "character.cursorGaze", settings.CursorGaze, warn));
                        break;

                    case "blink":
                        settings = settings.WithBlink(
                            ReadBool(property.Value, "character.blink", settings.Blink, warn));
                        break;

                    case "vrm":
                        settings = settings.WithVrmFileName(
                            ReadFileName(property.Value, "character.vrm", settings.VrmFileName, warn));
                        break;

                    case "scale":
                        settings = settings.WithScale(ReadNumber(
                            property.Value, "character.scale", settings.Scale,
                            SettingsMapping.ScaleMin, SettingsMapping.ScaleMax, SettingsMapping.ScaleStep, warn));
                        break;

                    case "walk":
                        settings = settings.WithWalk(
                            ReadBool(property.Value, "character.walk", settings.Walk, warn));
                        break;

                    default:
                        Warn(warn, $"Ignoring unknown key \"character.{property.Key}\"");
                        break;
                }
            }
            return settings;
        }

        /// <summary>
        /// ★ デスクトップだけの項目（→ MascotSettings.FrameRate の doc）。<b>audio / ui / character
        ///   と同じ作法</b>：オブジェクトでなければ既定を使い、未知キーは警告して無視する。
        /// </summary>
        private static MascotSettings ReadDisplay(JToken raw, MascotSettings settings, Action<string> warn)
        {
            var display = raw as JObject;
            if (display == null)
            {
                Warn(warn, $"display is not an object ({Describe(raw)}); using defaults");
                return settings;
            }

            foreach (var property in display)
            {
                switch (property.Key)
                {
                    case "frameRate":
                        settings = settings.WithFrameRate(
                            ReadFrameRate(property.Value, "display.frameRate", settings.FrameRate, warn));
                        break;

                    default:
                        Warn(warn, $"Ignoring unknown key \"display.{property.Key}\"");
                        break;
                }
            }
            return settings;
        }

        /// <summary>
        /// 繋ぎ方・接続先・トークン（→ <see cref="MascotSettings.Mode"/> ほかの doc）。
        ///
        /// ★ <b><c>mode</c> が無い・知らない値のときは <see cref="SettingsMapping.InferMode"/> で決める。</b>
        ///   <c>custom</c> と読んだときに <c>customToken</c> のキーが無ければ <c>token</c> を写す——
        ///   以前のファイルが、更新後も同じ先へ同じトークンで繋ぐため。
        ///   ★ キーがあって空のときは写さない（接続先を替えて空に戻した値を、元のトークンで埋めない）。
        /// </summary>
        private static MascotSettings ReadConnection(JToken raw, MascotSettings settings, Action<string> warn)
        {
            var connection = raw as JObject;
            if (connection == null)
            {
                Warn(warn, $"connection is not an object ({Describe(raw)}); using defaults");
                return settings;
            }

            string mode = null;
            var hasCustomToken = false;
            foreach (var property in connection)
            {
                switch (property.Key)
                {
                    case "mode":
                        mode = ReadMode(property.Value, "connection.mode", warn);
                        break;

                    case "serverUrl":
                        settings = settings.WithServerUrl(
                            ReadServerUrl(property.Value, "connection.serverUrl", settings.ServerUrl, warn));
                        break;

                    case "token":
                        settings = settings.WithToken(
                            ReadToken(property.Value, "connection.token", settings.Token, warn));
                        break;

                    case "customToken":
                        hasCustomToken = true;
                        settings = settings.WithCustomToken(
                            ReadToken(property.Value, "connection.customToken", settings.CustomToken, warn));
                        break;

                    case "tailscaleUrl":
                        settings = settings.WithTailscaleUrl(
                            ReadTailscaleUrl(property.Value, "connection.tailscaleUrl", settings.TailscaleUrl, warn));
                        break;

                    case "assetSync":
                        settings = settings.WithAssetSync(
                            ReadAssetSync(property.Value, "connection.assetSync", settings.AssetSync, warn));
                        break;

                    default:
                        Warn(warn, $"Ignoring unknown key \"connection.{property.Key}\"");
                        break;
                }
            }

            // ★ serverUrl と token は順不同で読むので、全部読み終えてから決める
            if (mode == null) mode = SettingsMapping.InferMode(settings.ServerUrl);
            settings = settings.WithMode(mode);
            if (mode == SettingsMapping.ModeCustom && !hasCustomToken)
            {
                settings = settings.WithCustomToken(settings.Token);
            }
            return settings;
        }

        /// <summary>知らない値・文字列でない値は <c>null</c>（呼び手が推定する）。</summary>
        private static string ReadMode(JToken value, string key, Action<string> warn)
        {
            if (value.Type != JTokenType.String)
            {
                Warn(warn, $"{key} is not a string ({value}); inferring it from serverUrl");
                return null;
            }

            var text = value.Value<string>().Trim();
            if (SettingsMapping.IsKnownMode(text)) return text;

            Warn(warn, $"{key} must be \"{SettingsMapping.ModeLan}\", \"{SettingsMapping.ModeTailscale}\" or " +
                       $"\"{SettingsMapping.ModeCustom}\" ({text}); inferring it from serverUrl");
            return null;
        }

        /// <summary>空文字は「未取得」。空でなければ Tailscale の範囲の <c>ws://</c> であること。</summary>
        private static string ReadTailscaleUrl(JToken value, string key, string fallback, Action<string> warn)
        {
            if (value.Type != JTokenType.String)
            {
                Warn(warn, $"{key} is not a string ({value}); using default");
                return fallback;
            }

            var text = value.Value<string>().Trim();
            if (text.Length == 0) return "";
            if (ServerUrl.IsTailscaleUrl(text)) return text;

            Warn(warn, $"{key} must be a ws:// URL of a Tailscale address (100.64.0.0/10) ({text}); using default");
            return fallback;
        }

        /// <summary>
        /// Android XR の空間固定パラメータ（→ <see cref="MascotSettings.XrHeight"/> ほかの doc）。
        /// <b>audio / ui / character / connection と同じ作法</b>：オブジェクトでなければ既定を使い、
        /// 未知キーは警告して無視する。
        /// </summary>
        private static MascotSettings ReadXr(JToken raw, MascotSettings settings, Action<string> warn)
        {
            var xr = raw as JObject;
            if (xr == null)
            {
                Warn(warn, $"xr is not an object ({Describe(raw)}); using defaults");
                return settings;
            }

            foreach (var property in xr)
            {
                switch (property.Key)
                {
                    case "height":
                        settings = settings.WithXrHeight(ReadXrNumber(
                            property.Value, "xr.height", settings.XrHeight,
                            SettingsMapping.XrHeightReadMin, SettingsMapping.XrHeightReadMax, warn));
                        break;

                    // ★★ 古い書式。height が無い（＝未換算）間だけ持つ意味がある値なので、
                    //   height と同じ既定へ倒さず「無い」を表す 0 へ落とす
                    //   （→ MascotSettings.XrLegacyScale の doc）
                    case "scale":
                        settings = settings.WithXrLegacyScale(ReadXrNumber(
                            property.Value, "xr.scale", settings.XrLegacyScale,
                            SettingsMapping.XrScaleMin, SettingsMapping.XrScaleMax, warn));
                        break;

                    case "distance":
                        settings = settings.WithXrDistance(ReadXrNumber(
                            property.Value, "xr.distance", settings.XrDistance,
                            SettingsMapping.XrDistanceMin, SettingsMapping.XrDistanceMax, warn));
                        break;

                    case "azimuth":
                        settings = settings.WithXrAzimuth(ReadXrNumber(
                            property.Value, "xr.azimuth", settings.XrAzimuth,
                            SettingsMapping.XrAzimuthMin, SettingsMapping.XrAzimuthMax, warn));
                        break;

                    case "feetBelowEye":
                        settings = settings.WithXrFeetBelowEye(ReadXrNumber(
                            property.Value, "xr.feetBelowEye", settings.XrFeetBelowEye,
                            SettingsMapping.XrFeetBelowEyeMin, SettingsMapping.XrFeetBelowEyeMax, warn));
                        break;

                    case "normalDimming":
                        settings = settings.WithXrDimming(ReadNumber(
                            property.Value, "xr.normalDimming", settings.XrDimming,
                            SettingsMapping.XrDimmingMin, SettingsMapping.XrDimmingMax,
                            SettingsMapping.XrDimmingStep, warn));
                        break;

                    // 読まないキー。書き戻さないので次の保存で消える
                    case "dimming":
                        break;

                    case "showPlanes":
                        settings = settings.WithXrShowPlanes(
                            ReadBool(property.Value, "xr.showPlanes", settings.XrShowPlanes, warn));
                        break;

                    case "planeOffset":
                        settings = settings.WithXrPlaneOffset(ReadNumber(
                            property.Value, "xr.planeOffset", settings.XrPlaneOffset,
                            SettingsMapping.XrPlaneOffsetMin, SettingsMapping.XrPlaneOffsetMax,
                            SettingsMapping.XrPlaneOffsetStep, warn));
                        break;

                    case "screenScale":
                        settings = settings.WithXrScreenScale(ReadNumber(
                            property.Value, "xr.screenScale", settings.XrScreenScale,
                            SettingsMapping.XrScreenScaleMin, SettingsMapping.XrScreenScaleMax,
                            SettingsMapping.XrScreenScaleStep, warn));
                        break;

                    case "handControl":
                        settings = settings.WithXrHandControl(
                            ReadBool(property.Value, "xr.handControl", settings.XrHandControl, warn));
                        break;

                    default:
                        Warn(warn, $"Ignoring unknown key \"xr.{property.Key}\"");
                        break;
                }
            }
            return settings;
        }

        /// <summary>空文字は「未指定」として通す。空でなければ <c>ws</c> / <c>wss</c> の絶対 URL であること。</summary>
        private static string ReadServerUrl(JToken value, string key, string fallback, Action<string> warn)
        {
            if (value.Type != JTokenType.String)
            {
                Warn(warn, $"{key} is not a string ({value}); using default");
                return fallback;
            }

            var text = value.Value<string>().Trim();
            if (text.Length == 0) return "";
            if (ServerUrl.IsValid(text)) return text;

            Warn(warn, $"{key} must be an absolute URL starting with ws:// or wss:// ({text}); using default");
            return fallback;
        }

        /// <summary>
        /// サーバーが生成するトークン（<c>core/src/server/lanToken.ts</c> の <c>TOKEN_PATTERN</c>）と
        /// 同じ文字集合に絞る。
        ///
        /// ★★ <b>ここが入口。</b> この値はそのまま WebSocket / HTTP のヘッダに載るので、
        ///   改行など制御文字を含む値を通すと、送信側の実装によっては例外や
        ///   ヘッダインジェクションになりうる。通す場所を1つに絞れば、送る側
        ///   （<c>SpeechClient</c> / <c>AudioFetcher</c>）は
        ///   検査を持たなくてよい。
        ///
        /// ★ <c>\A</c> / <c>\z</c> と <c>RegexOptions.None</c> の理由は <c>SpeechEpoch.Pattern</c> と同じ。
        /// </summary>
        private static readonly Regex TokenPattern = new Regex(@"\A[A-Za-z0-9_-]+\z", RegexOptions.None);

        /// <summary>
        /// ヘッダに載せてよいトークンか。★ ファイルから読んだ値だけでなく、サーバーから受け取った値も
        /// ヘッダに載せる前にここを通すこと（→ <see cref="TokenPattern"/>）。
        /// </summary>
        public static bool IsValidToken(string token)
        {
            return token != null && TokenPattern.IsMatch(token);
        }

        private static string ReadToken(JToken value, string key, string fallback, Action<string> warn)
        {
            if (value.Type != JTokenType.String)
            {
                Warn(warn, $"{key} is not a string ({value}); using default");
                return fallback;
            }

            var text = value.Value<string>().Trim();
            // ★ 空文字は「未指定」（→ MascotSettings.Token の doc）。検査の対象外
            if (text.Length == 0) return "";
            if (IsValidToken(text)) return text;

            // ★ 値そのものは出さない。トークンをログに残さない規律は MascotRunner と揃える
            Warn(warn, $"{key} may contain only alphanumerics, _ and -; using default");
            return fallback;
        }

        /// <summary>
        /// ★★ 許可リスト（<see cref="SettingsMapping.AssetSyncAuto"/> / <see cref="SettingsMapping.AssetSyncOff"/>）。
        ///   知らない値は既定に倒す——<see cref="ReadServerUrl"/> / <see cref="ReadToken"/> と同じ厳しさ。
        /// </summary>
        private static string ReadAssetSync(JToken value, string key, string fallback, Action<string> warn)
        {
            if (value.Type != JTokenType.String)
            {
                Warn(warn, $"{key} is not a string ({value}); using default");
                return fallback;
            }

            var text = value.Value<string>().Trim();
            if (text == SettingsMapping.AssetSyncAuto || text == SettingsMapping.AssetSyncOff) return text;

            Warn(warn, $"{key} must be \"{SettingsMapping.AssetSyncAuto}\" or \"{SettingsMapping.AssetSyncOff}\"" +
                       $" ({text}); using default");
            return fallback;
        }

        private static bool ReadBool(JToken value, string key, bool fallback, Action<string> warn)
        {
            if (value.Type == JTokenType.Boolean) return value.Value<bool>();
            Warn(warn, $"{key} is not a boolean ({value}); using default");
            return fallback;
        }

        /// <summary>
        /// 型が数値で、有限（NaN / Infinity ではない）であることを確かめて取り出す。
        /// </summary>
        private static bool TryReadFinite(JToken value, string key, Action<string> warn, out float raw)
        {
            raw = 0f;
            if (value.Type != JTokenType.Float && value.Type != JTokenType.Integer)
            {
                Warn(warn, $"{key} is not a number ({value}); using default");
                return false;
            }

            if (!TryValue(value, out raw) || float.IsNaN(raw) || float.IsInfinity(raw))
            {
                Warn(warn, $"{key} cannot be used as a number ({value}); using default");
                return false;
            }

            return true;
        }

        /// <summary>
        /// 数値を読んで、<b>刻みに丸めて範囲へ収める</b>。
        ///
        /// ★ <b>範囲外を「不正」として既定に倒さないこと。</b> 範囲を狭めたときに、
        ///   前の版で保存された値が全部既定へ飛ぶ。クランプなら「一番近い有効な値」に落ちる。
        /// ★ ただし<b>数値ですらない</b>ときは既定に倒す（クランプする先が無い）。
        /// </summary>
        private static float ReadNumber(
            JToken value, string key, float fallback, float min, float max, float step, Action<string> warn)
        {
            if (!TryReadFinite(value, key, warn, out var raw)) return fallback;

            var normalized = SettingsMapping.Normalize(raw, min, max, step);
            if (Math.Abs(normalized - raw) > step / 2f)
            {
                Warn(warn, $"{key} rounded to {SettingsMapping.Format(normalized)} (original: {SettingsMapping.Format(raw)})");
            }
            return normalized;
        }

        /// <summary>
        /// XR の空間固定パラメータ用の数値読み取り。<b>クランプしないこと</b>
        /// （→ <see cref="ReadFrameRate"/> と同じ判断）。
        ///
        /// ★ <b><see cref="ReadNumber"/>（音量。範囲外を刻みに丸めてクランプする）とは違う。</b>
        ///   ここは UI のスライダーを持たないので「一番近い有効な値」に丸める意味が無い。
        ///   型違い・非有限・範囲外はすべて警告して <paramref name="fallback"/> へ倒す。
        /// </summary>
        private static float ReadXrNumber(
            JToken value, string key, float fallback, float min, float max, Action<string> warn)
        {
            if (!TryReadFinite(value, key, warn, out var raw)) return fallback;

            if (raw < min || raw > max)
            {
                Warn(warn, $"{key} must be within {min} to {max} ({raw}); using default");
                return fallback;
            }

            return raw;
        }

        /// <summary>
        /// フレームレートを読んで、<b>選べる値（30 / 60）でなければ既定へ倒す</b>。
        ///
        /// ★ <b>クランプしないこと</b>（→ <see cref="SettingsMapping.NormalizeFrameRate"/>）。
        ///   選べる値がちょうど2つしか無いので、範囲外の値を「近い方」に丸める <see cref="ReadNumber"/>
        ///   の作法はここでは採らない。
        /// </summary>
        private static int ReadFrameRate(JToken value, string key, int fallback, Action<string> warn)
        {
            if (value.Type != JTokenType.Integer)
            {
                Warn(warn, $"{key} is not an integer ({value}); using default");
                return fallback;
            }

            // ★ 型検査を通っても int で取り出せるとは限らない（→ TryValue の doc）
            if (!TryValue<int>(value, out var raw))
            {
                Warn(warn, $"{key} must be 30 or 60 ({value}); using default {SettingsMapping.DefaultFrameRate}");
                return fallback;
            }

            var normalized = SettingsMapping.NormalizeFrameRate(raw);
            if (normalized != raw)
            {
                Warn(warn, $"{key} must be 30 or 60 ({raw}); using default {SettingsMapping.DefaultFrameRate}");
            }
            return normalized;
        }

        /// <summary>
        /// ★★ <b>ファイル名だけを受けること。</b> この値は
        /// <c>~/.config/chatter-agent/models/</c> に連結される。区切り文字を通すと
        /// <c>../../</c> でランタイムルートの外を読ませられる（<c>plugin/</c> の spool 命名で
        /// 一度潰した形と同じ）。ここは設定ファイルなので攻撃者を想定するというより、
        /// <b>手で書き換えた人が意図せず壊れた候補を作らないため</b>の門番。
        /// </summary>
        private static string ReadFileName(JToken value, string key, string fallback, Action<string> warn)
        {
            if (value.Type != JTokenType.String)
            {
                Warn(warn, $"{key} is not a string ({value}); using default");
                return fallback;
            }

            var text = value.Value<string>().Trim();
            if (text.Length == 0) return "";

            if (text.IndexOf('/') >= 0 || text.IndexOf('\\') >= 0 || text == "." || text == "..")
            {
                Warn(warn, $"{key} must be a bare file name (no path separators); using default");
                return fallback;
            }
            return text;
        }

        private static float Round(float value, float step)
        {
            return SettingsMapping.RoundToStep(value, step);
        }

        private static string Describe(JToken raw)
        {
            return raw == null ? "none" : raw.Type.ToString();
        }

        /// <summary>
        /// <c>JToken.Value&lt;T&gt;()</c> を例外から守る。Newtonsoft は <c>long</c> を超える整数を
        /// <c>BigInteger</c> で持つが <c>JTokenType</c> は <c>Integer</c> のままなので、型検査を
        /// 通った値でも取り出しが例外を投げることがある
        /// （→ <see cref="ChatterMascot.Protocol.SpeechFrameParser"/> の <c>TryAsInteger</c> と同じ罠。
        /// 例外の型は決め打ちにしない）。
        /// </summary>
        private static bool TryValue<T>(JToken token, out T value)
        {
            try
            {
                value = token.Value<T>();
                return true;
            }
            catch (Exception)
            {
                value = default;
                return false;
            }
        }

        private static void Warn(Action<string> warn, string message)
        {
            if (warn != null) warn(message);
        }
    }
}
