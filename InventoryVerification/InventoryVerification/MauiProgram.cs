using Microsoft.Extensions.Logging;
using CommunityToolkit.Maui;

namespace InventoryVerification
{
    public static class MauiProgram
    {
        /// <summary>
        /// 创建并配置 MAUI 应用实例。
        /// </summary>
        /// <returns>已完成服务、字体和社区工具包配置的 MAUI 应用。</returns>
        public static MauiApp CreateMauiApp()
        {
            var builder = MauiApp.CreateBuilder();
            builder
                .UseMauiApp<App>()
                .UseMauiCommunityToolkit()
                .ConfigureFonts(fonts =>
                {
                    fonts.AddFont("OpenSans-Regular.ttf", "OpenSansRegular");
                    fonts.AddFont("OpenSans-Semibold.ttf", "OpenSansSemibold");
                });

#if DEBUG
    		builder.Logging.AddDebug();
#endif

            return builder.Build();
        }
    }
}
