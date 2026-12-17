namespace TableSync.Models
{
    public class GenerateTableScriptsInfo
    {
        public int TotalGeneratedFiles { get; set; } = 0;
        public int TotalScriptsExecuted { get; set; } = 0;
        public string? RootPath {  get; set; }
        public required List<TableStatus> TableStatuses { get; set; }
    }

    public class TableStatus
    {
        public string? TableName { get; set; }
        public string? FileName { get; set; }
        public bool IsScriptExecuted { get; set; }
        public string? Message { get; set; }
    }
}
