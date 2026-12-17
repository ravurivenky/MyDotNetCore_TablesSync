namespace TableSync.Models
{
    public class ScriptExportResult
    {
        public string DatabaseName { get; set; } = string.Empty;
        public string OutputFolder { get; set; } = string.Empty;
        public bool Success { get; set; }
        public int TotalObjects { get; set; }
        public int TotalGenerated { get; set; }
        public int SuccessfulObjects { get; set; }
        public int FailedObjects { get; set; }
        public TimeSpan ExecutionTime { get; set; }
        // Total count of each object type identified in database
        public Dictionary<string, int> ObjectTypeCounts { get; set; }
            = new();

        // Generated object names grouped by object type
        public Dictionary<string, List<string>> GeneratedNames { get; set; }
            = new();
        public List<string> Errors { get; set; }
            = new();
    }
}
