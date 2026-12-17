using Microsoft.Data.SqlClient;
using Microsoft.SqlServer.Management.Common;
using Microsoft.SqlServer.Management.Sdk.Sfc;
using Microsoft.SqlServer.Management.Smo;
using System.Data;
using System.Reflection;
using System.Text;
using System.Text.RegularExpressions;
using TableSync.Models;

namespace TableSync.Services
{
    public static class UtilityService
    {
        private static readonly HashSet<string> SupportedTypes =
        new(StringComparer.OrdinalIgnoreCase)
        {
                    "Table",
                    "View",
                    "StoredProcedure",
                    "UserDefinedFunction",
                    "Trigger",
                    "DdlTrigger",
                    "Synonym",
                    "Sequence",
                    "UserDefinedDataType",
                    "UserDefinedTableType",
                    "Schema",
                    "Default",
                    "Rule"
        };

        #region Get Database objects
        // SMO EnumObjects() is synchronous.
        // This method runs on a background thread.
        private static List<Urn> GetDatabaseObjects(string connectionString)
        {
            var connection = new ServerConnection
            {
                ConnectionString = connectionString
            };

            var server = new Server(connection);

            try
            {
                connection.Connect();

                Database database = server.Databases[connection.DatabaseName];

                if (database == null)
                {
                    throw new InvalidOperationException(
                        $"Database '{connection.DatabaseName}' not found.");
                }

                DataTable objectTable = database.EnumObjects();

                if (!objectTable.Columns.Contains("Urn"))
                {
                    string columns = string.Join(
                        ", ",
                        objectTable.Columns
                            .Cast<DataColumn>()
                            .Select(c => c.ColumnName));

                    throw new InvalidOperationException(
                        $"Urn column not found. Available columns: {columns}");
                }

                var objects = new List<Urn>();

                foreach (DataRow row in objectTable.Rows)
                {
                    string urnValue =
                        Convert.ToString(row["Urn"]) ?? string.Empty;

                    if (string.IsNullOrWhiteSpace(urnValue))
                        continue;

                    var urn = new Urn(urnValue);

                    string objectType = urn.Type;

                    if (!SupportedTypes.Contains(objectType))
                        continue;

                    string schemaName = GetAttribute(urn, "Schema");

                    if (IsSystemSchema(schemaName))
                        continue;

                    SqlSmoObject smoObject = server.GetSmoObject(urn);

                    if (IsSystemObject(smoObject))
                        continue;

                    objects.Add(urn);
                }

                return objects;
            }
            finally
            {
                connection.Disconnect();
            }
        }

        // =========================================================
        // 3. GET DATABASE OBJECTS ASYNCHRONOUSLY
        // =========================================================
        public static async Task<List<Urn>> GetDatabaseObjectsAsync(string connectionString,
            CancellationToken cancellationToken)
        {
            return await Task.Run(
                () => UtilityService.GetDatabaseObjects(connectionString),
                cancellationToken);
        }

        // =========================================================
        // 8. GET URN ATTRIBUTE
        // =========================================================
        public static string GetAttribute(
            Urn urn,
            string attributeName)
        {
            try
            {
                return urn.GetAttribute(attributeName) ?? string.Empty;
            }
            catch
            {
                return string.Empty;
            }
        }

        // =========================================================
        // 9. CHECK SYSTEM SCHEMA
        // =========================================================
        private static bool IsSystemSchema(string schemaName)
        {
            return schemaName.Equals(
                       "sys",
                       StringComparison.OrdinalIgnoreCase)
                   ||
                   schemaName.Equals(
                       "INFORMATION_SCHEMA",
                       StringComparison.OrdinalIgnoreCase);
        }

        // =========================================================
        // 10. CHECK SYSTEM OBJECT
        // =========================================================
        private static bool IsSystemObject(
            SqlSmoObject smoObject)
        {
            PropertyInfo property = smoObject.GetType()
                .GetProperty("IsSystemObject");

            if (property == null ||
                property.PropertyType != typeof(bool))
            {
                return false;
            }

            return (bool)property.GetValue(smoObject)!;
        }

        #endregion



        // =====================================================
        // QUOTE SQL IDENTIFIERS
        // =====================================================
        public static string Quote(string name)
        {
            return "[" + name.Replace("]", "]]") + "]";
        }


        // =====================================================
        // BUILD SOURCE SELECT QUERY
        // =====================================================
        public static string BuildSourceQuery(
            string schema,
            string table,
            List<string> columns,EncryptionKeyInfo? keyInfo,
            HashSet<string>? encryptedColumns)
        {
            var expressions = columns.Select(column =>
            {
                if (encryptedColumns !=null && encryptedColumns.Contains(column))
                {
                    return UtilityService.DecryptColumnQuery(column);
                }

                return UtilityService.Quote(column);
            });
            string query = $"SELECT {string.Join(", ", expressions)} " +
                           $"FROM {UtilityService.Quote(schema)}.{UtilityService.Quote(table)};"; ;
            if (encryptedColumns?.Count > 0)
            {
                if(keyInfo != null)
                {
                    query = UtilityService.OpenSymmetricKeyQuery(keyInfo) +
                            $"SELECT {string.Join(", ", expressions)} " +
                            $"FROM {UtilityService.Quote(schema)}.{UtilityService.Quote(table)};" +
                            UtilityService.CloseSymmetricKeyQuery(keyInfo.SymmetricKeyName);
                }
                else
                {
                    throw new ArgumentNullException("EncryptionKeyInfo missing.");
                }
            }
                return query;
        }

        // =====================================================
        // EXECUTE SQL
        // =====================================================
        public static async Task ExecuteNonQueryAsync(
            SqlConnection connection,
            string sql,
            CancellationToken cancellationToken)
        {
            using (var command =
                new SqlCommand(sql, connection))
            {
                command.CommandTimeout = 0;

                await command.ExecuteNonQueryAsync(cancellationToken);
            }
        }

        // =====================================================
        // CREATE TEMPORARY STAGING TABLE
        // =====================================================
        public static string BuildStagingQuery(
            string schema,
            string table,
            List<string> columns,EncryptionKeyInfo? keyInfo,
            HashSet<string>? encryptedColumns=null)
        {
            var expressions = columns.Select(column =>
            {
                if (encryptedColumns !=null && encryptedColumns.Contains(column))
                {
                    return
                        $"CONVERT(varchar(max), NULL) AS {UtilityService.Quote(column)}";
                }

                return UtilityService.Quote(column);
            });

            string target =
                $"{UtilityService.Quote(schema)}.{UtilityService.Quote(table)}";

            string query = $"SELECT TOP (0) {string.Join(", ", expressions)} " +
                           $"INTO #TransferStage " +
                           $"FROM {target};";

            if (encryptedColumns?.Count > 0)
            {
                if(keyInfo != null)
                {
                    query = UtilityService.OpenSymmetricKeyQuery(keyInfo) +
                    $"SELECT TOP (0) {string.Join(", ", expressions)} " +
                    $"INTO #TransferStage " +
                    $"FROM {target};" +
                    UtilityService.CloseSymmetricKeyQuery(keyInfo.SymmetricKeyName);
                }
                else
                {
                    throw new ArgumentNullException("EncryptionKeyInfo missing.");
                }
            }
            return query;
        }

        // =====================================================
        // BUILD DESTINATION INSERT QUERY
        // =====================================================
        public static string BuildDestinationQuery(
            string schema,
            string table,
            List<string> columns,
            EncryptionKeyInfo? encryption=null,
            HashSet<string>? encryptedColumns=null,
            bool? hasIdentity=null)
        {
            
            string target =
                $"{UtilityService.Quote(schema)}.{UtilityService.Quote(table)}";

            string keyName = (encryption != null) ?
                            encryption.SymmetricKeyName.Replace("'", "''") :
                            "";

            var expressions = columns.Select(column =>
            {
                if (encryptedColumns != null && encryptedColumns.Contains(column))
                {
                    return UtilityService.EncryptColumnQuery(keyName, column);
                }
                return UtilityService.Quote(column);
            });

            string columnList = string.Join(
                ", ", columns.Select(UtilityService.Quote));

            string identityOn = (hasIdentity !=null && hasIdentity==true)
                ? $"SET IDENTITY_INSERT {target} ON;"
                : "";

            string identityOff = (hasIdentity != null && hasIdentity == true)
                ? $"SET IDENTITY_INSERT {target} OFF;"
                : "";
            string query = $"INSERT INTO {target} ({columnList})" +
                           $"SELECT {string.Join(", ", expressions)}" +
                           $"FROM #TransferStage;"; 

            if (encryption != null && encryptedColumns != null)
            {
                query = $"{UtilityService.OpenSymmetricKeyQuery(encryption)}" +
                        $"INSERT INTO {target} ({columnList})" +
                        $"SELECT {string.Join(", ", expressions)}" +
                        $"FROM #TransferStage;" +
                        $"{UtilityService.CloseSymmetricKeyQuery(encryption.SymmetricKeyName)}";
            }
            return $@"DELETE FROM {target};
                     {identityOn}
                     {query}
                     {identityOff}";
        }

        // =====================================================
        // GET TABLE COLUMNS
        // =====================================================
        public static async Task<List<string>> GetColumnsAsync(
            SqlConnection connection,
            string schema,
            string table,
            CancellationToken cancellationToken)
        {
            const string sql = @"
            SELECT c.name
            FROM sys.columns c
            INNER JOIN sys.tables t
                ON c.object_id = t.object_id
            INNER JOIN sys.schemas s
                ON t.schema_id = s.schema_id
            INNER JOIN sys.types ty
                ON c.user_type_id = ty.user_type_id
            WHERE s.name = @Schema
              AND t.name = @Table
              AND c.is_computed = 0
              AND ty.name NOT IN ('timestamp', 'rowversion')
            ORDER BY c.column_id;";

            var columns = new List<string>();

            using (var command =
                new SqlCommand(sql, connection))
            {
                command.Parameters.Add(
                    "@Schema", SqlDbType.NVarChar, 128).Value = schema;

                command.Parameters.Add(
                    "@Table", SqlDbType.NVarChar, 128).Value = table;

                using (var reader =
                    await command.ExecuteReaderAsync(cancellationToken))
                {
                    while (await reader.ReadAsync(cancellationToken))
                        columns.Add(reader.GetString(0));
                }
            }

            if (columns.Count == 0)
                throw new InvalidOperationException(
                    $"No insertable columns found in {schema}.{table}.");

            return columns;
        }

        //============================================
        // Get Table Records Count
        //============================================
        public static async Task<long> GetTableRecordCountAsync(string connectionString,
   string schemaName,
   string tableName,CancellationToken cancellationToken=default)
        {
            string sql = $@"
        SELECT COUNT_BIG(*)
        FROM [{schemaName.Replace("]", "]]")}].[{tableName.Replace("]", "]]")}]";

            using var connection = new SqlConnection(connectionString);

            await connection.OpenAsync();

            using var command = new SqlCommand(sql, connection);

            var result = await command.ExecuteScalarAsync(cancellationToken);

            return Convert.ToInt64(result);
        }

        public static async Task ExecuteScriptAsync(
     string sqlScript, string? connectionString = null,
     CancellationToken cancellationToken = default)
        {
            if (string.IsNullOrWhiteSpace(sqlScript))
                return;

            // Split SQL script using GO batch separator.
            List<string> batches = Regex.Split(
                sqlScript,
                @"^\s*GO\s*(?:--.*)?$",
                RegexOptions.IgnoreCase | RegexOptions.Multiline
            ).ToList();

            batches.RemoveAll(string.IsNullOrWhiteSpace);
            if (batches[0].Contains("USE", StringComparison.OrdinalIgnoreCase))
            {
                batches.RemoveAt(0);
            }

            await using SqlConnection connection =
                new SqlConnection(connectionString);

            await connection.OpenAsync(cancellationToken);

            foreach (string batch in batches)
            {
                if (string.IsNullOrWhiteSpace(batch))
                    continue;

                await using SqlCommand command =
                    new SqlCommand(batch, connection);

                command.CommandTimeout = 120;

                await command.ExecuteNonQueryAsync(cancellationToken);
            }
        }

        public static async Task<bool> DropTableAsync(
   string connectionString,
   string schemaName,
   string tableName)
        {
            string sql = $@"
        IF OBJECT_ID(
            QUOTENAME(@SchemaName) + '.' + QUOTENAME(@TableName),
            'U'
        ) IS NOT NULL
        BEGIN
            DECLARE @SQL NVARCHAR(MAX);

            SET @SQL =
                N'DROP TABLE ' +
                QUOTENAME(@SchemaName) + '.' +
                QUOTENAME(@TableName);

            EXEC sp_executesql @SQL;

            SELECT CAST(1 AS BIT);
        END
        ELSE
        BEGIN
            SELECT CAST(0 AS BIT);
        END";

            using var connection = new SqlConnection(connectionString);

            await connection.OpenAsync();

            using var command = new SqlCommand(sql, connection);

            command.Parameters.AddWithValue("@SchemaName", schemaName);
            command.Parameters.AddWithValue("@TableName", tableName);

            return Convert.ToBoolean(await command.ExecuteScalarAsync());
        }

        public static async Task<DropAllTablesResult> DropAllTablesAsync(
    string connectionString,
    bool dryRun = true,
    bool confirmDropAllTables = false,
    CancellationToken cancellationToken = default)
        {
            if (string.IsNullOrWhiteSpace(connectionString))
                throw new ArgumentException("Connection string is required.");

            if (!dryRun && !confirmDropAllTables)
                throw new InvalidOperationException(
                    "Explicit confirmation is required to drop all tables.");

            using var connection = new SqlConnection(connectionString);

            await connection.OpenAsync(cancellationToken);

            using var transaction =
                connection.BeginTransaction(IsolationLevel.Serializable);

            try
            {
                // 1. Retrieve all user-defined tables.
                const string tableSQL = @"
            SELECT
                t.object_id,
                s.name AS SchemaName,
                t.name AS TableName
            FROM sys.tables t
            INNER JOIN sys.schemas s
                ON s.schema_id = t.schema_id
            WHERE t.is_ms_shipped = 0;";

                var tables = new Dictionary<int, (string Schema, string Name)>();

                using (var command = new SqlCommand(
                    tableSQL, connection, transaction))
                using (var reader = await command.ExecuteReaderAsync(cancellationToken))
                {
                    while (await reader.ReadAsync(cancellationToken))
                    {
                        tables.Add(
                            reader.GetInt32(0),
                            (reader.GetString(1), reader.GetString(2)));
                    }
                }

                if (tables.Count == 0)
                {
                    transaction.Commit();

                    return new DropAllTablesResult
                    {
                        Success = true,
                        Executed = !dryRun,
                        Message = "No user-defined tables found."
                    };
                }

                // 2. Retrieve foreign key relationships and constraint names.
                const string fkSQL = @"
            SELECT
                fk.name,
                c.object_id AS ChildObjectId,
                SCHEMA_NAME(c.schema_id) AS ChildSchema,
                c.name AS ChildTable,
                p.object_id AS ParentObjectId
            FROM sys.foreign_keys fk
            INNER JOIN sys.tables c
                ON c.object_id = fk.parent_object_id
            INNER JOIN sys.tables p
                ON p.object_id = fk.referenced_object_id
            WHERE c.is_ms_shipped = 0
              AND p.is_ms_shipped = 0;";

                var foreignKeys = new List<(
                    string Name,
                    int ChildId,
                    string ChildSchema,
                    string ChildTable,
                    int ParentId)>();

                using (var command = new SqlCommand(
                    fkSQL, connection, transaction))
                using (var reader = await command.ExecuteReaderAsync(cancellationToken))
                {
                    while (await reader.ReadAsync(cancellationToken))
                    {
                        foreignKeys.Add((
                            reader.GetString(0),
                            reader.GetInt32(1),
                            reader.GetString(2),
                            reader.GetString(3),
                            reader.GetInt32(4)
                        ));
                    }
                }

                // 3. Build parent-child relationships.
                var parentsByChild = tables.Keys.ToDictionary(
                    id => id,
                    id => new HashSet<int>());

                var childrenByParent = tables.Keys.ToDictionary(
                    id => id,
                    id => new HashSet<int>());

                foreach (var fk in foreignKeys)
                {
                    parentsByChild[fk.ChildId].Add(fk.ParentId);
                    childrenByParent[fk.ParentId].Add(fk.ChildId);
                }

                // 4. Initialize hierarchy levels and indegree.
                var indegree = new Dictionary<int, int>();

                var levels = new Dictionary<int, int>();

                foreach (var tableId in tables.Keys)
                {
                    indegree[tableId] = parentsByChild[tableId].Count;

                    levels[tableId] = 0;
                }

                // 5. Find root tables.
                var queue = new Queue<int>();

                foreach (var tableId in tables.Keys
                             .Where(id => indegree[id] == 0))
                {
                    queue.Enqueue(tableId);
                }

                // 6. Calculate unlimited hierarchy levels.
                var processed = new HashSet<int>();

                while (queue.Count > 0)
                {
                    int parentId = queue.Dequeue();

                    if (!processed.Add(parentId))
                        continue;

                    foreach (var childId in childrenByParent[parentId])
                    {
                        levels[childId] = Math.Max(
                            levels[childId],
                            levels[parentId] + 1);

                        indegree[childId]--;

                        // Process only after all parents are processed.
                        if (indegree[childId] == 0)
                        {
                            queue.Enqueue(childId);
                        }
                    }
                }

                // 7. Create drop order.
                // Deepest child tables are dropped first.
                // Cyclic tables are placed last.
                var orderedTables = tables.Keys
                    .Select(id => new
                    {
                        Id = id,
                        Level = processed.Contains(id) ? levels[id] : -1,
                        Schema = tables[id].Schema,
                        Name = tables[id].Name
                    })
                    .OrderBy(x => x.Level < 0 ? 1 : 0)
                    .ThenByDescending(x => x.Level)
                    .ThenBy(x => x.Schema)
                    .ThenBy(x => x.Name)
                    .ToList();

                var tableNames = orderedTables
                    .Select(x => $"{x.Schema}.{x.Name}")
                    .ToList();

                // 8. Dry-run: return the planned drop order without changes.
                if (dryRun)
                {
                    transaction.Rollback();

                    return new DropAllTablesResult
                    {
                        Success = true,
                        Executed = false,
                        TotalTables = tableNames.Count,
                        Tables = tableNames,
                        Message = "Dry run completed. No tables were dropped."
                    };
                }

                // 9. Drop all foreign key constraints first.
                // This handles multiple parents and circular dependencies.
                foreach (var fk in foreignKeys)
                {
                    string dropFKSQL = $@"
                     ALTER TABLE
                         {Quote(fk.ChildSchema)}.
                         {Quote(fk.ChildTable)}
                     DROP CONSTRAINT
                         {Quote(fk.Name)};";

                    using var command = new SqlCommand(
                        dropFKSQL, connection, transaction);

                    command.CommandTimeout = 120;

                    await command.ExecuteNonQueryAsync(cancellationToken);
                }

                // 10. Drop tables in hierarchy order.
                foreach (var table in orderedTables)
                {
                    string dropTableSQL = $@"
                    DROP TABLE
                    {Quote(table.Schema)}.
                    {Quote(table.Name)};";

                    using var command = new SqlCommand(
                        dropTableSQL, connection, transaction);

                    command.CommandTimeout = 120;

                    await command.ExecuteNonQueryAsync(cancellationToken);
                }

                // 11. Commit after all tables are successfully dropped.
                transaction.Commit();

                return new DropAllTablesResult
                {
                    Success = true,
                    Executed = true,
                    TotalTables = tableNames.Count,
                    Tables = tableNames,
                    Message = "All user-defined tables dropped successfully."
                };
            }
            catch
            {
                // Roll back all changes if anything fails.

                try
                {
                    transaction.Rollback();
                }
                catch
                {
                    // Preserve the original exception.
                }

                throw;
            }
        }


        // =====================================================
        // VALIDATE TABLE
        // =====================================================
        public static async Task ValidateTableAsync(
            SqlConnection connection,
            string schema,
            string table,
            CancellationToken cancellationToken)
        {
            const string sql = @"
            SELECT COUNT_BIG(*)
            FROM sys.tables t
            INNER JOIN sys.schemas s
                ON t.schema_id = s.schema_id
            WHERE s.name = @Schema
              AND t.name = @Table;";

            using (var command =
                new SqlCommand(sql, connection))
            {
                command.Parameters.Add(
                    "@Schema", SqlDbType.NVarChar, 128).Value = schema;

                command.Parameters.Add(
                    "@Table", SqlDbType.NVarChar, 128).Value = table;

                long count = Convert.ToInt64(
                    await command.ExecuteScalarAsync(cancellationToken));

                if (count == 0)
                    throw new InvalidOperationException(
                        $"Table not found: {schema}.{table}");
            }
        }

        // =====================================================
        // CHECK IDENTITY COLUMN
        // =====================================================
        public static async Task<bool> HasIdentityColumnAsync(
            SqlConnection connection,
            string schema,
            string table,
            List<string> transferColumns,
            CancellationToken cancellationToken)
        {
            const string sql = @"
            SELECT c.name
            FROM sys.columns c
            INNER JOIN sys.tables t
                ON c.object_id = t.object_id
            INNER JOIN sys.schemas s
                ON t.schema_id = s.schema_id
            WHERE s.name = @Schema
              AND t.name = @Table
              AND c.is_identity = 1;";

            using (var command =
                new SqlCommand(sql, connection))
            {
                command.Parameters.Add(
                    "@Schema", SqlDbType.NVarChar, 128).Value = schema;

                command.Parameters.Add(
                    "@Table", SqlDbType.NVarChar, 128).Value = table;

                object identityColumn = await command.ExecuteScalarAsync(
                    cancellationToken);

                return identityColumn != null &&
                       identityColumn != DBNull.Value &&
                       transferColumns.Contains(
                           Convert.ToString(identityColumn),
                           StringComparer.Ordinal);
            }
        }


        // =====================================================
        // DISCOVER CERTIFICATE AND SYMMETRIC KEY
        // =====================================================
        public static async Task<EncryptionKeyInfo> DiscoverEncryptionKeyAsync(
            SqlConnection connection,
            CancellationToken cancellationToken)
        {
            const string sql = @"
            SELECT DISTINCT
                sk.name AS SymmetricKeyName,
                c.name AS CertificateName
            FROM sys.symmetric_keys sk
            INNER JOIN sys.key_encryptions ke
                ON ke.key_id = sk.symmetric_key_id
            INNER JOIN sys.certificates c
                ON c.thumbprint = ke.thumbprint
            WHERE sk.name NOT LIKE '##%'
              AND c.name NOT LIKE '##%'
              AND c.pvt_key_encryption_type_desc <> 'NO_PRIVATE_KEY'
            ORDER BY sk.name, c.name;";

            var candidates = new List<EncryptionKeyInfo>();

            using (var command =
                new SqlCommand(sql, connection))
            {
                using (var reader =
                    await command.ExecuteReaderAsync(cancellationToken))
                {
                    while (await reader.ReadAsync(cancellationToken))
                    {
                        candidates.Add(new EncryptionKeyInfo
                        {
                            SymmetricKeyName = reader.GetString(0),
                            CertificateName = reader.GetString(1)
                        });
                    }
                }
            }

            if (candidates.Count == 0)
            {
                throw new InvalidOperationException(
                    $"No certificate-protected user symmetric key found " +
                    $"in database {connection.Database}.");
            }

            if (candidates.Count > 1)
            {
                string names = string.Join(
                    "; ",
                    candidates.Select(x =>
                        x.SymmetricKeyName + " / " + x.CertificateName));

                throw new InvalidOperationException(
                    "Multiple encryption key pairs found. " +
                    "Automatic selection is unsafe. Candidates: " + names);
            }

            return candidates[0];
        }

        // =====================================================
        // OPEN SYMMETRIC KEY QUERY
        // =====================================================
        public static string OpenSymmetricKeyQuery(
          EncryptionKeyInfo keyInfo)
        {
            return
                $"OPEN SYMMETRIC KEY {UtilityService.Quote(keyInfo.SymmetricKeyName)} " +
                $"DECRYPTION BY CERTIFICATE {UtilityService.Quote(keyInfo.CertificateName)};";
        }

        // =====================================================
        // CLOSE SYMMETRIC KEY QUERY
        // =====================================================
        public static string CloseSymmetricKeyQuery(
          string symmetricKeyName)
        {
            return $"CLOSE SYMMETRIC KEY {symmetricKeyName};";
        }

        public static string DecryptColumnQuery(string columnName)
        {
            return $"CONVERT(varchar(max), " +
                   $"DecryptByKey({UtilityService.Quote(columnName)})) " +
                   $"AS {UtilityService.Quote(columnName)}";
        }
        public static string EncryptColumnQuery(string symmetricKeyName,string columnName)
        {
            return $"EncryptByKey(" +
                   $"KEY_GUID(N'{symmetricKeyName}'), " +
                   $"CONVERT(VARBINARY(MAX),{UtilityService.Quote(columnName)}))";
        }



        // =====================================================
        // VALIDATE OPEN KEY
        // =====================================================
        public static async Task ValidateOpenKeyAsync(
            SqlConnection connection,
            EncryptionKeyInfo keyInfo,
            CancellationToken cancellationToken)
        {
            string keyName = keyInfo.SymmetricKeyName.Replace("'", "''");

            string sql = $"SELECT KEY_GUID(N'{keyName}');";

            using (var command =
                new SqlCommand(sql, connection))
            {
                object value = await command.ExecuteScalarAsync(
                    cancellationToken);

                if (value == null || value == DBNull.Value)
                {
                    throw new InvalidOperationException(
                        $"Unable to open symmetric key: {keyInfo.SymmetricKeyName}");
                }
            }
        }

        // =====================================================
        // VALIDATE ENCRYPTED COLUMN TYPES
        // =====================================================
        public static async Task ValidateBinaryColumnsAsync(
            SqlConnection connection,
            string schema,
            string table,
            HashSet<string> encryptedColumns,
            CancellationToken cancellationToken)
        {
            const string sql = @"
            SELECT c.name, ty.name
            FROM sys.columns c
            INNER JOIN sys.tables t
                ON c.object_id = t.object_id
            INNER JOIN sys.schemas s
                ON t.schema_id = s.schema_id
            INNER JOIN sys.types ty
                ON c.user_type_id = ty.user_type_id
            WHERE s.name = @Schema
              AND t.name = @Table;";

            var types = new Dictionary<string, string>(
                StringComparer.OrdinalIgnoreCase);

            using (var command =
                new SqlCommand(sql, connection))
            {
                command.Parameters.Add(
                    "@Schema", SqlDbType.NVarChar, 128).Value = schema;

                command.Parameters.Add(
                    "@Table", SqlDbType.NVarChar, 128).Value = table;

                using (var reader =
                    await command.ExecuteReaderAsync(cancellationToken))
                {
                    while (await reader.ReadAsync(cancellationToken))
                    {
                        types[reader.GetString(0)] =
                            reader.GetString(1);
                    }
                }
            }

            foreach (string column in encryptedColumns)
            {
                if (!types.TryGetValue(column, out string type) ||
                    (type != "binary" && type != "varbinary"))
                {
                    throw new InvalidOperationException(
                        $"Encrypted column {column} must use binary or varbinary.");
                }
            }
        }

        // =====================================================
        // VALIDATE Decrypted columns data
        // =====================================================
        public static async Task ValidateDecryptionAsync(
                SqlConnection connection,
                string schemaName,
                string tableName,
                HashSet<string> encryptedColumns,
                EncryptionKeyInfo keyInfo,
                CancellationToken cancellationToken)
        {
            foreach (string column in encryptedColumns)
            {
                string sql = $@"
            {UtilityService.OpenSymmetricKeyQuery(keyInfo)}
            SELECT COUNT_BIG(*)
            FROM {UtilityService.Quote(schemaName)}.{UtilityService.Quote(tableName)}
            WHERE {UtilityService.Quote(column)} IS NOT NULL
              AND CONVERT(varchar(max), DecryptByKey({UtilityService.Quote(column)})) IS NULL;
            {UtilityService.CloseSymmetricKeyQuery(keyInfo.SymmetricKeyName)}";

                using (var command = new SqlCommand(sql, connection))
                {
                    long failedCount = Convert.ToInt64(
                        await command.ExecuteScalarAsync(cancellationToken));

                    if (failedCount > 0)
                    {
                        throw new InvalidOperationException(
                            $"Decryption failed for column '{column}' " +
                            $"in table '{schemaName}.{tableName}'. " +
                            $"Affected records: {failedCount}.");
                    }
                }
            }
        }

        public async static Task WriteScriptToFileAsync(string script, string path)
        {
            try
            {
                if (!Path.Exists(Path.GetDirectoryName(path)))
                {
                    Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                }
                //await File.WriteAllBytesAsync(path, Encoding.UTF8.GetBytes(script));
                await File.WriteAllTextAsync(path, script);
            }
            catch (Exception ex)
            {
                throw new Exception($"failed to write script: {ex.Message}");
            }
        }

        public static Dictionary<string, int> GetObjectTypeCounts(
    List<Urn> objects)
        {
            return objects
                .GroupBy(
                    obj => GetObjectTypeName(obj.Type),
                    StringComparer.OrdinalIgnoreCase)
                .ToDictionary(
                    group => group.Key,
                    group => group.Count(),
                    StringComparer.OrdinalIgnoreCase);
        }

        private static string GetObjectTypeName(string objectType)
        {
            return objectType switch
            {
                "Table" => "Tables",

                "StoredProcedure" => "Stored Procedures",

                "View" => "Views",

                "UserDefinedFunction" => "Functions",

                "Trigger" => "Triggers",

                "Synonym" => "Synonyms",

                "UserDefinedDataType" => "User Defined Types",

                "Schema" => "Schemas",

                "Sequence" => "Sequences",

                "Default" => "Defaults",

                "Rule" => "Rules",

                "UserDefinedAggregate" => "User Defined Aggregates",

                _ => objectType
            };
        }
    }
}
