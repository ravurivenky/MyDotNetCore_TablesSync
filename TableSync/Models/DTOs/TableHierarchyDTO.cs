namespace TableSync.Models.DTOs
{
    public class TableHierarchyDTO
    {
        public string SchemaName { get; set; } = string.Empty;
        public string TableName { get; set; } = string.Empty;
        public int Level { get; set; }
        // First parent table
        public string? ParentTable { get; set; }
        // All parent tables
        public List<string> ParentTables { get; set; } = new();
        // Total number of distinct parent tables
        public int ParentTablesCount { get; set; }
        public bool HasForeignKey { get; set; }

        /*
Level	Meaning	                        Explanation
0	    Root tables	                    Tables that do not have any parent tables (no incoming foreign-key references).
1	    First-level child tables	    Tables that directly reference Level 0 tables.
2	    Second-level child tables	    Tables whose parent tables belong to Level 1 or lower.
3	    Third-level child tables	    Tables whose deepest parent is at Level 2.
4	    Fourth-level child tables	    Tables whose deepest parent is at Level 3.
N	    Further-level child tables	    Continues dynamically based on foreign-key relationships.
-1	    Circular dependency	            Tables involved in circular dependencies or dependent on tables involved in circular dependencies.
        */
    }
}
