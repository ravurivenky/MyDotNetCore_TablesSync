namespace TableSync.Models
{
    public class TableTransferResult
    {
        public string? TableName { get; set; }
        public string? Status { get; set; }
        public long TotalCount { get; set; }
        public long ProcessedCount { get; set; }
        public long BatchCount { get; set; }
        public long FailedCount { get; set; }
        public string? ErrorMessage { get; set; }
    }
}
