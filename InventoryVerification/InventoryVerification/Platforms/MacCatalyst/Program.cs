using ObjCRuntime;
using UIKit;

namespace InventoryVerification
{
    public class Program
    {
        /// <summary>
        /// Mac Catalyst 应用入口方法。
        /// </summary>
        /// <param name="args">应用启动参数。</param>
        static void Main(string[] args)
        {
            // if you want to use a different Application Delegate class from "AppDelegate"
            // you can specify it here.
            UIApplication.Main(args, null, typeof(AppDelegate));
        }
    }
}
