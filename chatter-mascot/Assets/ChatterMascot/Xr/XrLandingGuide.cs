using UnityEngine;
using UnityEngine.Rendering;

namespace ChatterMascot.Xr
{
    /// <summary>
    /// キャラクターをつまんで動かしている間、離したらどの面に降りるかを、足元から真下へ引く線と
    /// 着地点の点で見せるだけの係。<b>着地は決めない。</b> 着地点は <see cref="XrGrab"/> が、
    /// 離したときと同じ探索から渡す。
    ///
    /// ★ <b>ワールドに置く。<c>ModelAnchor</c> の子にしない</b> —— 縮尺が掛かる（→ <see cref="XrCursorView"/>）。
    /// ★ <b>明るい色だけを使う。</b> グラスは加算表示なので、暗い色は透けて見えなくなる。
    /// </summary>
    [DisallowMultipleComponent]
    public sealed class XrLandingGuide : MonoBehaviour
    {
        /// <summary>足元が着地点よりこれ以上高いときだけ出す（m）。</summary>
        public const float MinGapMeters = 0.02f;

        private const float LineWidthMeters = 0.004f;

        private static readonly Color LineColor = new Color(0.66f, 0.78f, 0.98f, 1f);

        private XrCursorView _dot;
        private LineRenderer _line;
        private Material _lineMaterial;
        private bool _built;
        private bool _buildFailed;

        /// <summary>足元から <paramref name="groundY"/> の高さまでの線と点を出す。足元が十分高くなければ隠す。</summary>
        public void Show(Vector3 feet, float groundY, Vector3 cameraPosition)
        {
            if (feet.y - groundY <= MinGapMeters)
            {
                Hide();
                return;
            }

            if (!_built) Build();
            if (_buildFailed) return;

            var ground = new Vector3(feet.x, groundY, feet.z);
            _line.SetPosition(0, feet);
            _line.SetPosition(1, ground);
            _line.enabled = true;
            _dot.Show(ground, cameraPosition, XrCursorView.Look.Point, false);
        }

        public void Hide()
        {
            if (!_built || _buildFailed) return;
            _line.enabled = false;
            _dot.Hide();
        }

        private void Build()
        {
            _built = true;

            var source = Resources.Load<Material>("WalkArea");
            if (source == null)
            {
                Debug.LogWarning("[Mascot] XR landing guide: could not load the WalkArea material, not drawing the guide");
                _buildFailed = true;
                return;
            }

            _lineMaterial = new Material(source);
            _lineMaterial.SetColor("_BaseColor", LineColor);

            _line = gameObject.AddComponent<LineRenderer>();
            _line.useWorldSpace = true;
            _line.positionCount = 2;
            _line.widthMultiplier = LineWidthMeters;
            _line.shadowCastingMode = ShadowCastingMode.Off;
            _line.receiveShadows = false;
            _line.sharedMaterial = _lineMaterial;
            _line.enabled = false;

            _dot = new GameObject("Landing Dot").AddComponent<XrCursorView>();
            _dot.transform.SetParent(transform, false);
        }

        private void OnDestroy()
        {
            if (_lineMaterial != null) Destroy(_lineMaterial);
        }
    }
}
