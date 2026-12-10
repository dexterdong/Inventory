using Foundation;

namespace InventoryVerification
{
    [Register("AppDelegate")]
    public class AppDelegate : MauiUIApplicationDelegate
    {
        /// <summary>
        /// 创建由共享 MAUI 程序入口配置的应用实例。
        /// </summary>
        /// <returns>已配置的 MAUI 应用。</returns>
        protected override MauiApp CreateMauiApp() => MauiProgram.CreateMauiApp();
    }
}
