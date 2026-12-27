using System;
using System.Threading.Tasks;
using UniGLTF;
using UnityEngine;

namespace ChatterMascot.Vrm
{
    /// <summary>素の <c>.glb</c>（VRM でない 3D モデル）を実行時に読み込む。</summary>
    public static class GlbLoader
    {
        /// <returns>読み込めたモデル。失敗したら警告を出して null。</returns>
        public static async Task<GameObject> LoadAsync(byte[] bytes, string path)
        {
            try
            {
                var generator = new UrpGltfMaterialDescriptorGenerator();
                // ★ URP/Lit はビルドに入れていないので、既定のままだと材質が作れない。
                //   プロパティ名が互換の専用シェーダーに差し替える
                var shader = Resources.Load<Shader>("WidgetLit");
                generator.PbrMaterialImporter.Shader = shader;
                generator.DefaultMaterialImporter.Shader = shader;

                var instance = await GltfUtility.LoadBytesAsync(path, bytes, new RuntimeOnlyAwaitCaller(), generator);
                instance.ShowMeshes();
                return instance.gameObject;
            }
            catch (Exception e)
            {
                Debug.LogWarning($"[Mascot] Could not load {path}: {e.Message}");
                return null;
            }
        }
    }
}
