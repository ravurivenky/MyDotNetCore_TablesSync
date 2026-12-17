namespace TableSync.Models
{
    public class DropAllTablesResult
    {
        public bool Success { get; set; }
        public bool Executed { get; set; }
        public int TotalTables { get; set; }
        public List<string> Tables { get; set; } = new();
        public string Message { get; set; } = string.Empty;
    }
}
