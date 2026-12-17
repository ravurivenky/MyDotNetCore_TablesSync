namespace TableSync.Models.DTOs
{
    public sealed class DatabaseScriptResult
    {
        public string DatabaseName { get; set; } = string.Empty;

        public string Category { get; set; } = string.Empty;

        public string ObjectType { get; set; } = string.Empty;

        public string? SchemaName { get; set; }

        public string ObjectName { get; set; } = string.Empty;

        public string? ParentObjectName { get; set; }

        public string ScriptType { get; set; } = string.Empty;

        public string? Script { get; set; }

        public bool IsSupported { get; set; }

        public string? Message { get; set; }
    }
}
