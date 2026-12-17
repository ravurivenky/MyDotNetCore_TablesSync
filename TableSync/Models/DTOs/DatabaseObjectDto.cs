namespace TableSync.Models.DTOs
{
    public sealed class DatabaseObjectDto: DatabaseObject
    {
        public string Category { get; set; } = string.Empty;
        public string? ParentObjectName { get; set; }
        public string? Details { get; set; }
        public int? TotalColumns { get; set; }

        // Actual JSON array of column names
        public List<string>? ColumnNames { get; set; }
    }
    public class DatabaseObject
    {
        public string SchemaName { get; set; } = string.Empty;
        public string ObjectName { get; set; } = string.Empty;
        public string ObjectType { get; set; } = string.Empty;

    }
}
