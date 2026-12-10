using Microsoft.UI.Xaml;

// To learn more about WinUI, the WinUI project structure,
// and more about our project templates, see: http://aka.ms/winui-project-info.

namespace InventoryVerification.WinUI
{
    /// <summary>
    /// Provides application-specific behavior to supplement the default Application class.
    /// </summary>
    public partial class App : MauiWinUIApplication
    {
        /// <summary>
        /// Initializes the singleton application object.  This is the first line of authored code
        /// executed, and as such is the logical equivalent of main() or WinMain().
        /// </summary>
        /// <summary>
        /// 初始化 Windows 平台应用实例。
        /// </summary>
        public App()
        {
            this.InitializeComponent();
        }

        /// <summary>
        /// 创建由共享 MAUI 程序入口配置的应用实例。
        /// </summary>
        /// <returns>已配置的 MAUI 应用。</returns>
        protected override MauiApp CreateMauiApp() => MauiProgram.CreateMauiApp();
    }

}
