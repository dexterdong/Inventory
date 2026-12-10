using Microsoft.Extensions.DependencyInjection;

namespace InventoryVerification
{
    public partial class App : Application
    {
        /// <summary>
        /// 初始化应用实例及主组件。
        /// </summary>
        public App()
        {
            InitializeComponent();
        }

        /// <summary>
        /// 创建应用的主窗口。
        /// </summary>
        /// <param name="activationState">应用激活状态。</param>
        /// <returns>包含应用 Shell 的主窗口。</returns>
        protected override Window CreateWindow(IActivationState? activationState)
        {
            return new Window(new AppShell());
        }
    }
}