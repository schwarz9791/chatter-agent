#if UNITY_ANDROID && !UNITY_EDITOR
using System;
using UnityEngine;

namespace ChatterMascot.Xr
{
    /// <summary><c>ScreenReceiver.java</c> の static メソッドを呼ぶ口。毎フレーム呼ぶので、クラスは作り回さない。</summary>
    internal static class XrScreenJava
    {
        private const string JavaClass = "tech.sukima.chattermascot.ScreenReceiver";
        private const string JniClass = "tech/sukima/chattermascot/ScreenReceiver";

        private static AndroidJavaClass _class;

        private static AndroidJavaClass Class => _class ??= new AndroidJavaClass(JavaClass);

        internal static void Send(string method, params object[] args) => Class.CallStatic(method, args);

        internal static T Query<T>(string method, params object[] args) => Class.CallStatic<T>(method, args);

        /// <summary>
        /// Surface のネイティブのハンドルを渡す（レイヤーが返すのは <c>IntPtr</c> なので JNI で直接呼ぶ）。
        /// <paramref name="width"/> / <paramref name="height"/> は板を作ったときの映像の大きさで、受信側が今の大きさと照らす。
        /// </summary>
        internal static void AttachSurface(int stream, IntPtr surface, int width, int height)
        {
            var cls = AndroidJNI.FindClass(JniClass);
            if (cls == IntPtr.Zero)
            {
                Debug.LogError("[Mascot] XR screen: ScreenReceiver class not found");
                return;
            }
            try
            {
                var method = AndroidJNI.GetStaticMethodID(cls, "attachSurface", "(ILjava/lang/Object;II)V");
                var args = new jvalue[4];
                args[0].i = stream;
                args[1].l = surface;
                args[2].i = width;
                args[3].i = height;
                AndroidJNI.CallStaticVoidMethod(cls, method, args);
            }
            finally
            {
                AndroidJNI.DeleteLocalRef(cls);
            }
        }
    }
}
#endif
