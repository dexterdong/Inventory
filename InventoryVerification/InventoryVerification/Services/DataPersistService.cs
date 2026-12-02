using InventoryVerification.Shared.Models;

namespace InventoryVerification.Services
{
    public class DataPersistService
    {
        private readonly string _savePath = Path.Combine(FileSystem.AppDataDirectory, "inventory_state.json");

        public void Save(List<InventorySheet> sheets)
        {
            var json = System.Text.Json.JsonSerializer.Serialize(sheets);
            File.WriteAllText(_savePath, json);
        }

        public List<InventorySheet>? Load()
        {
            if (!File.Exists(_savePath)) return null;
            var json = File.ReadAllText(_savePath);
            return System.Text.Json.JsonSerializer.Deserialize<List<InventorySheet>>(json);
        }
    }
}
