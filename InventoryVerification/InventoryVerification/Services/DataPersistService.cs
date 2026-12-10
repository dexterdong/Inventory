using InventoryVerification.Shared.Models;

namespace InventoryVerification.Services
{
    public class DataPersistService
    {
        private readonly string _savePath = Path.Combine(FileSystem.AppDataDirectory, "inventory_state.json");

        /// <summary>
        /// 将盘点工作表序列化并保存到本地文件。
        /// </summary>
        /// <param name="sheets">需要保存的盘点工作表列表。</param>
        public void Save(List<InventorySheet> sheets)
        {
            var json = System.Text.Json.JsonSerializer.Serialize(sheets);
            File.WriteAllText(_savePath, json);
        }

        /// <summary>
        /// 从本地文件加载并反序列化盘点工作表。
        /// </summary>
        /// <returns>已保存的盘点工作表；文件不存在时返回 null。</returns>
        public List<InventorySheet>? Load()
        {
            if (!File.Exists(_savePath)) return null;
            var json = File.ReadAllText(_savePath);
            return System.Text.Json.JsonSerializer.Deserialize<List<InventorySheet>>(json);
        }
    }
}
