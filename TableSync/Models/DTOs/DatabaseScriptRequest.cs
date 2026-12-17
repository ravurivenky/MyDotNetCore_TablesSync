namespace TableSync.Models.DTOs
{
    public sealed class DatabaseScriptRequest
    {
        public string DatabaseName { get; set; } = string.Empty;
        public string Category { get; set; } = string.Empty;
        public string ObjectType { get; set; } = string.Empty;
        public string? SchemaName { get; set; }
        public string ObjectName { get; set; } = string.Empty;
        public string? ParentObjectName { get; set; }

        // true = CREATE OR ALTER where supported
        // false = CREATE
        public bool UseCreateOrAlter { get; set; }
    }
}
