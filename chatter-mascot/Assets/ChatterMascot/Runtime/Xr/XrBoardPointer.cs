using System.Collections.Generic;
using UnityEngine;

namespace ChatterMascot.Xr
{
    /// <summary>Mac へ送る操作 1 件。<see cref="Kind"/> に応じて使う値が変わる。</summary>
    public readonly struct BoardPointerEvent
    {
        public enum Type
        {
            /// <summary>位置とボタン（<see cref="Buttons"/>）。</summary>
            Pointer,

            /// <summary>位置（<see cref="Uv"/>）で、<see cref="Delta"/> ぶん中身を動かす。</summary>
            Scroll,
        }

        public readonly Type Kind;
        public readonly Vector2 Uv;
        public readonly int Buttons;
        public readonly Vector2 Delta;

        private BoardPointerEvent(Type kind, Vector2 uv, int buttons, Vector2 delta)
        {
            Kind = kind;
            Uv = uv;
            Buttons = buttons;
            Delta = delta;
        }

        public static BoardPointerEvent Pointer(Vector2 uv, int buttons) =>
            new BoardPointerEvent(Type.Pointer, uv, buttons, Vector2.zero);

        public static BoardPointerEvent Scroll(Vector2 uv, Vector2 delta) =>
            new BoardPointerEvent(Type.Scroll, uv, 0, delta);
    }

    /// <summary>
    /// 板の中身でつまんでから離すまでの 1 回の操作を、Mac の操作に直す。<b>純粋ロジック。</b>
    /// 動かさず離せば左クリック、長押しの前に動かせばスクロール、長押しで構えてから動かせば左ドラッグ、
    /// 構えたまま動かさず離せば右クリック。
    ///
    /// ★ 遊びは、つまんだ瞬間のレイと今のレイの<b>角度</b>で見る。板の大きさや距離に依らない。
    /// ★ 押している間は uv が板の外へ出ても端に寄せたものを渡す（呼び出し側）。離れた（種別 8）は
    ///   押している間は送らないので、ここは扱わない。
    /// ★ テスト asmdef が <c>ChatterMascot.Xr</c> を参照しないので、<see cref="XrGrabRules"/> と
    ///   同じく Runtime に置く。
    /// </summary>
    public sealed class XrBoardPinch
    {
        /// <summary>動かしたとみなす、つまんだ瞬間からのレイの角度（度）。手の震えを許す遊び。</summary>
        public const float SlopDegrees = 1.5f;

        /// <summary>止めたままこれだけ経つと「構えた」状態になる（秒）。</summary>
        public const float HoldSeconds = 0.5f;

        public const int ButtonLeft = 1;
        public const int ButtonRight = 2;

        private enum Phase
        {
            Idle,
            Undecided,
            Scrolling,
            Armed,
            Dragging,
        }

        private Phase _phase;
        private Vector2 _uv0;
        private Vector2 _lastUv;
        private Vector3 _direction0;
        private float _startedAt;

        /// <summary>つまんでいる最中か。</summary>
        public bool Active => _phase != Phase.Idle;

        /// <summary>長押しで構えた（右クリックかドラッグに入れる）状態か。カーソルの見た目を変える。</summary>
        public bool Armed => _phase == Phase.Armed;

        /// <summary>つまんだ瞬間に呼ぶ。</summary>
        public void Begin(Vector2 uv, Vector3 rayDirection, float now)
        {
            _phase = Phase.Undecided;
            _uv0 = uv;
            _lastUv = uv;
            _direction0 = rayDirection;
            _startedAt = now;
        }

        /// <summary>
        /// つまんでいる間、毎フレーム呼ぶ。離したフレーム（<paramref name="pinching"/> が false）で
        /// 最後の操作を出して終わる。
        /// </summary>
        public void Step(Vector2 uv, Vector3 rayDirection, bool pinching, float now, List<BoardPointerEvent> output)
        {
            if (_phase == Phase.Idle) return;

            if (!pinching)
            {
                Release(uv, output);
                _phase = Phase.Idle;
                return;
            }

            var moved = Vector3.Angle(_direction0, rayDirection) > SlopDegrees;
            if (_phase == Phase.Undecided)
            {
                // ★ 長押しと移動が同じフレームで決まったら、害の小さいスクロールに倒す
                if (moved) _phase = Phase.Scrolling;
                else if (now - _startedAt >= HoldSeconds) _phase = Phase.Armed;
            }

            if (_phase == Phase.Armed && moved)
            {
                _phase = Phase.Dragging;
                output.Add(BoardPointerEvent.Pointer(_uv0, ButtonLeft));
                _lastUv = _uv0;
            }

            if (_phase == Phase.Scrolling)
            {
                // ★ 中身が手に付いてくる向き。uv の v は下向きに増えるので、そのまま「中身が下へ動く」になる
                if (uv != _lastUv) output.Add(BoardPointerEvent.Scroll(_uv0, uv - _lastUv));
                _lastUv = uv;
            }
            else if (_phase == Phase.Dragging && uv != _lastUv)
            {
                output.Add(BoardPointerEvent.Pointer(uv, ButtonLeft));
                _lastUv = uv;
            }
        }

        /// <summary>
        /// 離さずに中断する（追跡が外れた・板が消えた）。クリックにはせず、押している最中（ドラッグ）の
        /// ボタンだけ離す。
        /// </summary>
        public void Cancel(Vector2 uv, List<BoardPointerEvent> output)
        {
            if (_phase == Phase.Dragging) output.Add(BoardPointerEvent.Pointer(uv, 0));
            _phase = Phase.Idle;
        }

        private void Release(Vector2 uv, List<BoardPointerEvent> output)
        {
            switch (_phase)
            {
                case Phase.Undecided:
                    output.Add(BoardPointerEvent.Pointer(_uv0, ButtonLeft));
                    output.Add(BoardPointerEvent.Pointer(_uv0, 0));
                    break;
                case Phase.Armed:
                    output.Add(BoardPointerEvent.Pointer(_uv0, ButtonRight));
                    output.Add(BoardPointerEvent.Pointer(_uv0, 0));
                    break;
                case Phase.Dragging:
                    output.Add(BoardPointerEvent.Pointer(uv, 0));
                    break;
            }
        }
    }

    /// <summary>マウスのホイールの量。<b>純粋関数。</b></summary>
    public static class XrBoardWheel
    {
        /// <summary>ホイール 1 ノッチを Mac の映像上のピクセルに直す量。端末で見て合わせる。</summary>
        public const float PixelsPerNotch = 40f;

        /// <summary>
        /// ホイールの向きの符号（x, y）。正は、中身が右・下へ動く向き。
        /// 上へ回すと中身が下へ動き、右へ回すと中身が左へ動く（見える範囲が右へ進む）。端末で見て合わせる。
        /// </summary>
        public static readonly Vector2 Sign = new Vector2(-1f, 1f);

        /// <summary>ホイールの値を、映像の幅・高さに対する比へ直す。</summary>
        public static Vector2 Delta(Vector2 notches, int videoWidth, int videoHeight)
        {
            if (videoWidth <= 0 || videoHeight <= 0) return Vector2.zero;
            return new Vector2(
                notches.x * Sign.x * PixelsPerNotch / videoWidth,
                notches.y * Sign.y * PixelsPerNotch / videoHeight);
        }
    }
}
