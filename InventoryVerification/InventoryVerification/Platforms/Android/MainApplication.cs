using Android.App;
using Android.Runtime;

namespace InventoryVerification
{
    [Application]
    public class MainApplication : MauiApplication
    {
        /// <summary>
        /// 初始化 Android 平台主应用实例。
        /// </summary>
        /// <param name="handle">托管对象句柄。</param>
        /// <param name="ownership">句柄所有权模式。</param>
        public MainApplication(IntPtr handle, JniHandleOwnership ownership)
            : base(handle, ownership)
        {
        }

        /// <summary>
        /// 创建由共享 MAUI 程序入口配置的应用实例。
        /// </summary>
        /// <returns>已配置的 MAUI 应用。</returns>
        protected override MauiApp CreateMauiApp() => MauiProgram.CreateMauiApp();
    }
}
