using Microsoft.Data.SqlClient;
using TableSync.Models.DTOs;
namespace TablesSync.Services
{
    public class TableHierarchyService
    {
        private readonly string _connectionString;
        public TableHierarchyService(IConfiguration configuration)
        {
            _connectionString = configuration.GetConnectionString("DevConnection")
                ?? throw new InvalidOperationException("DevConnection not found.");
        }
        public TableHierarchyService(string connectionString)
        {
            _connectionString = connectionString 
                ?? throw new InvalidOperationException("connectionString not found.");
        }

        #region old
        ////get all tables in Hierarchy order(level-0:Parent,levl-1:Child-Parent,level-2:grandChild-Child) only
        //public async Task<List<TableHierarchyDTO>> GetAllTablesAsync_old()
        //{
        //    var tables = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        //    var relationsips = new List<(string Parent, string Child)>();

        //    const string tableSQL = @"
        //                            SELECT SCHEMA_NAME(schema_id) AS SchemaName
        //                            	  ,[name] AS TableName
        //                            FROM sys.tables
        //                            WHERE is_ms_shipped=0
        //                            ";

        //    const string fkSQL = @"
        //                         SELECT SCHEMA_NAME(p.schema_id)+'.'+p.[name] AS ParentTable
        //                         	  ,SCHEMA_NAME(c.schema_id)+'.'+c.[name] AS ChildTable
        //                         FROM sys.foreign_keys fk
        //                         INNER JOIN sys.tables p
        //                          ON p.object_id=fk.referenced_object_id
        //                         INNER JOIN sys.tables c
        //                          ON c.object_id=fk.parent_object_id                
        //                        ";
        //    using var connection = new SqlConnection(_connectionString);
        //    await connection.OpenAsync();

        //    using (var command = new SqlCommand(tableSQL, connection))
        //    using (var reader = await command.ExecuteReaderAsync())
        //    {
        //        while (await reader.ReadAsync())
        //        {
        //            tables.Add(reader["SchemaName"] + "." + reader["TableName"]);
        //        }
        //    }

        //    using (var command = new SqlCommand(fkSQL, connection))
        //    using (var reader = await command.ExecuteReaderAsync())
        //    {
        //        while (await reader.ReadAsync())
        //        {
        //            relationsips.Add((reader["ParentTable"].ToString()!, reader["ChildTable"].ToString()!));
        //        }
        //    }

        //    var childrenByParent = relationsips.GroupBy(r => r.Parent, StringComparer.OrdinalIgnoreCase)
        //                                     .ToDictionary(g => g.Key,
        //                                                   g => g.Select(x => x.Child).Distinct(StringComparer.OrdinalIgnoreCase).ToList(),
        //                                                   StringComparer.OrdinalIgnoreCase
        //                                                  );
        //    var childTables = new HashSet<string>(relationsips.Select(r => r.Child), StringComparer.OrdinalIgnoreCase);

        //    var result = new List<TableHierarchyDTO>();
        //    var visited = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        //    //start with tables that have no parent.
        //    var queue = new Queue<(string table, int Level, string? Parent)>();
        //    foreach (var tableName in tables.Where(t => !childTables.Contains(t)).OrderBy(t => t))
        //    {
        //        queue.Enqueue((tableName, 0, null));
        //    }

        //    while (queue.Count > 0)
        //    {
        //        var (table, level, parent) = queue.Dequeue();
        //        if (!visited.Add(table))
        //        {
        //            continue;
        //        }
        //        var parts = table.Split('.', 2);
        //        result.Add(new TableHierarchyDTO
        //        {
        //            SchemaName = parts[0],
        //            TableName = parts[1],
        //            Level = level,
        //            ParentTable = parent,
        //            HasForeignKey = relationsips.Any(r => r.Child.Equals(table, StringComparison.OrdinalIgnoreCase))
        //        });

        //        if (!childrenByParent.TryGetValue(table, out var children))
        //        {
        //            continue;
        //        }

        //        foreach (var child in children)
        //        {
        //            if (!visited.Contains(child))
        //            {
        //                queue.Enqueue((child, level + 1, table));
        //            }
        //        }
        //    }
        //    // Include tables in disconnected cycles or otherwise
        //    // unreachable components. their true level needs analysis.
        //    foreach (var table in tables.OrderBy(t => t))
        //    {
        //        if (!visited.Add(table))
        //        {
        //            continue;
        //        }
        //        var parts = table.Split('.', 2);
        //        result.Add(new TableHierarchyDTO
        //        {
        //            SchemaName = parts[0],
        //            TableName = parts[1],
        //            Level = 0,
        //            ParentTable = relationsips.FirstOrDefault(r => r.Child.Equals(table, StringComparison.OrdinalIgnoreCase)).Parent,
        //            HasForeignKey = relationsips.Any(r => r.Child.Equals(table, StringComparison.OrdinalIgnoreCase))
        //        });
        //    }
        //    return result.OrderBy(x => x.Level).ThenBy(x => x.SchemaName).ThenBy(x => x.TableName).ToList();
        //}
        #endregion

        /// <summary>
        /// Retrieves all user-defined tables from the database and builds
        /// a hierarchical structure based on their foreign key relationships.
        /// Supports unlimited hierarchy levels and multiple parent tables.
        /// Calculates the hierarchy level of each table, identifies root tables,
        /// tracks parent tables and their count, and handles circular dependencies.
        /// Tables involved in circular dependencies or dependent on cyclic relationships
        /// are assigned a hierarchy level of -1.
        /// </summary>
        /// <returns>
        /// A task representing the asynchronous operation, containing a list of
        /// TableHierarchyDTO objects with schema name, table name, hierarchy level,
        /// parent table information, parent table count, and foreign key status.
        /// </returns>
        public async Task<List<TableHierarchyDTO>> GetAllTablesAsync()
        {
            var tables = new HashSet<string>(
                StringComparer.OrdinalIgnoreCase);

            var relationships = new HashSet<(string Parent, string Child)>();

            const string tableSQL = @"
        SELECT
            SCHEMA_NAME(schema_id) AS SchemaName,
            [name] AS TableName
        FROM sys.tables
        WHERE is_ms_shipped = 0;";

            const string fkSQL = @"
        SELECT
            SCHEMA_NAME(p.schema_id) + '.' + p.[name] AS ParentTable,
            SCHEMA_NAME(c.schema_id) + '.' + c.[name] AS ChildTable
        FROM sys.foreign_keys fk
        INNER JOIN sys.tables p
            ON p.object_id = fk.referenced_object_id
        INNER JOIN sys.tables c
            ON c.object_id = fk.parent_object_id
        WHERE p.is_ms_shipped = 0
          AND c.is_ms_shipped = 0;";

            using var connection = new SqlConnection(_connectionString);

            await connection.OpenAsync();

            // 1. Retrieve all user tables
            using (var command = new SqlCommand(tableSQL, connection))
            using (var reader = await command.ExecuteReaderAsync())
            {
                while (await reader.ReadAsync())
                {
                    string schemaName = reader.GetString(0);
                    string tableName = reader.GetString(1);

                    tables.Add($"{schemaName}.{tableName}");
                }
            }

            // 2. Retrieve all foreign key relationships
            using (var command = new SqlCommand(fkSQL, connection))
            using (var reader = await command.ExecuteReaderAsync())
            {
                while (await reader.ReadAsync())
                {
                    string parent = reader.GetString(0);
                    string child = reader.GetString(1);

                    relationships.Add((parent, child));
                }
            }

            // 3. Create parent-child dictionaries
            var parentsByChild = tables.ToDictionary(
                table => table,
                table => new HashSet<string>(
                    StringComparer.OrdinalIgnoreCase),
                StringComparer.OrdinalIgnoreCase);

            var childrenByParent = tables.ToDictionary(
                table => table,
                table => new HashSet<string>(
                    StringComparer.OrdinalIgnoreCase),
                StringComparer.OrdinalIgnoreCase);

            foreach (var (parent, child) in relationships)
            {
                if (!parentsByChild.ContainsKey(child) ||
                    !childrenByParent.ContainsKey(parent))
                {
                    continue;
                }

                parentsByChild[child].Add(parent);

                childrenByParent[parent].Add(child);
            }

            // 4. Initialize indegree and hierarchy levels
            var indegree = new Dictionary<string, int>(
                StringComparer.OrdinalIgnoreCase);

            var levels = new Dictionary<string, int>(
                StringComparer.OrdinalIgnoreCase);

            foreach (var table in tables)
            {
                indegree[table] = parentsByChild[table].Count;

                levels[table] = 0;
            }

            // 5. Find root tables (tables without parents)
            var queue = new Queue<string>();

            foreach (var table in tables
                         .Where(t => indegree[t] == 0)
                         .OrderBy(t => t, StringComparer.OrdinalIgnoreCase))
            {
                queue.Enqueue(table);
            }

            // 6. Process hierarchy using Kahn's algorithm
            var processed = new HashSet<string>(
                StringComparer.OrdinalIgnoreCase);

            while (queue.Count > 0)
            {
                string parent = queue.Dequeue();

                if (!processed.Add(parent))
                    continue;

                foreach (var child in childrenByParent[parent])
                {
                    // Child level = maximum parent level + 1
                    levels[child] = Math.Max(
                        levels[child],
                        levels[parent] + 1);

                    // Process child only after all parents are processed
                    indegree[child]--;

                    if (indegree[child] == 0)
                    {
                        queue.Enqueue(child);
                    }
                }
            }

            // 7. Build final hierarchy result
            var result = new List<TableHierarchyDTO>(tables.Count);

            foreach (var table in tables)
            {
                var parts = table.Split('.', 2);

                var parentTables = parentsByChild[table]
                    .OrderBy(
                        p => p,
                        StringComparer.OrdinalIgnoreCase)
                    .ToList();

                bool isCyclicOrCycleDependent =
                    !processed.Contains(table);

                result.Add(new TableHierarchyDTO
                {
                    SchemaName = parts[0],

                    TableName = parts[1],

                    // -1 indicates cyclic or cycle-dependent tables
                    Level = isCyclicOrCycleDependent
                        ? -1
                        : levels[table],

                    ParentTable = parentTables.FirstOrDefault(),

                    ParentTables = parentTables,

                    ParentTablesCount = parentTables.Count,

                    HasForeignKey = parentTables.Count > 0
                });
            }

            // 8. Sort final result
            return result
                .OrderBy(x => x.Level < 0 ? 1 : 0)
                .ThenBy(x => x.Level)
                .ThenBy(x => x.SchemaName)
                .ThenBy(x => x.TableName)
                .ToList();
        }

        public string GetConnectionString()
        {
            return _connectionString;
        }
    }
}
