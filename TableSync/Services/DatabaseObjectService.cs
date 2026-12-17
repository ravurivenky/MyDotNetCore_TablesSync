using Microsoft.Data.SqlClient;
using System.Data;
using System.Text.Json;
using TableSync.Models.DTOs;

namespace TableSync.Services
{
    public sealed class DatabaseObjectService
    {
        private const int CommandTimeoutSeconds = 60;

        private string InventoryQuery = GetDatabaseObjectsQuery();

        private readonly string _connectionString;

        public DatabaseObjectService(IConfiguration configuration)
        {
            _connectionString =
                configuration.GetConnectionString("DevConnection")
                ?? throw new InvalidOperationException(
                    "SQL Server connection string is missing.");
        }
        public DatabaseObjectService(string connectionString)
        {
            _connectionString =
                connectionString
                ?? throw new InvalidOperationException(
                    "SQL Server connection string is missing.");
        }

        public async Task<DatabaseInventoryDto> GetDatabaseObjectsAsync(
            //string databaseName,
            CancellationToken cancellationToken=default)
        {
            var result = new List<DatabaseObjectDto>();

            //// Build a connection string for the requested database.
            //var builder = new SqlConnectionStringBuilder(_connectionString)
            //{
            //    InitialCatalog = databaseName
            //};

            await using var connection =
                new SqlConnection(_connectionString);

            await connection.OpenAsync(cancellationToken);

            // Execute a read-only metadata query.
            await using var command = new SqlCommand(
                GetDatabaseObjectsQuery(),
                connection);

            command.CommandType = CommandType.Text;
            command.CommandTimeout = 60;

            await using var reader =
                await command.ExecuteReaderAsync(cancellationToken);

            while (await reader.ReadAsync(cancellationToken))
            {
                // SQL returns ColumnNamesJson as a JSON string.
                List<string>? columnNames = null;

                if (!reader.IsDBNull(7))
                {
                    var columnNamesJson = reader.GetString(7);

                    columnNames =
                        JsonSerializer.Deserialize<List<string>>(
                            columnNamesJson);
                }

                var item = new DatabaseObjectDto
                {
                    Category = reader.GetString(0),

                    ObjectType = reader.GetString(1),

                    SchemaName = reader.IsDBNull(2)
                        ? null
                        : reader.GetString(2),

                    ObjectName = reader.GetString(3),

                    ParentObjectName = reader.IsDBNull(4)
                        ? null
                        : reader.GetString(4),

                    Details = reader.IsDBNull(5)
                        ? null
                        : reader.GetString(5),

                    TotalColumns = reader.IsDBNull(6)
                        ? null
                        : reader.GetInt32(6),

                    ColumnNames = columnNames
                };

                result.Add(item);
            }

            return CreateInventory(connection.Database,result);
        }

        //get all tables
        public async Task<IEnumerable<DatabaseObject>> GetAllTables()
        {
            DatabaseInventoryDto dbObjects = await GetDatabaseObjectsAsync();
            IEnumerable<DatabaseObject> result = dbObjects.ObjectGroups.SelectMany(og => og.Objects).Where(og => og.ObjectType == "USER_TABLE").Select(d => new DatabaseObject
            {
               SchemaName=d.SchemaName,
                ObjectType = d.ObjectType== "USER_TABLE"? "Table":"",
                ObjectName = d.ObjectName
            });
            return result;
        }

        //get all SP's
        public async Task<IEnumerable<DatabaseObject>> GetStoredProcedures()
        {
            DatabaseInventoryDto dbObjects =await GetDatabaseObjectsAsync();
            IEnumerable<DatabaseObject> result = dbObjects.ObjectGroups.SelectMany(og => og.Objects).Where(og=>og.ObjectType== "SQL_STORED_PROCEDURE").Select(d => new DatabaseObject
            {
               SchemaName=d.SchemaName,ObjectType = d.ObjectType,ObjectName = d.ObjectName
            });
            return result;
        }

        //get all Functions
        public async Task<IEnumerable<DatabaseObject>> GetFunctions()
        {
            DatabaseInventoryDto dbObjects = await GetDatabaseObjectsAsync();
            IEnumerable<DatabaseObject> result = dbObjects.ObjectGroups.SelectMany(og => og.Objects).Where(og => og.ObjectType == "SQL_SCALAR_FUNCTION").Select(d => new DatabaseObject
            {
                SchemaName=d.SchemaName,
                ObjectType = d.ObjectType,
                ObjectName=d.ObjectName
            }); 
            return result;
        }

        //get all Views
        public async Task<IEnumerable<DatabaseObject>> GetAllViews()
        {
            DatabaseInventoryDto dbObjects = await GetDatabaseObjectsAsync();
            IEnumerable<DatabaseObject> result = dbObjects.ObjectGroups.SelectMany(og => og.Objects).Where(og => og.ObjectType == "VIEW").Select(d => new DatabaseObject
            {
                SchemaName=d.SchemaName,
                ObjectName=d.ObjectName,
                ObjectType = d.ObjectType

            });
            return result;
        }

        //get SP's, Functions, Views
        public async Task<IEnumerable<DatabaseObject>> GetSPs_Funcs_Views()
        {
            DatabaseInventoryDto dbObjects = await GetDatabaseObjectsAsync();
            var result = dbObjects.ObjectGroups.SelectMany(og => og.Objects)
                .Where(og => 
                            og.ObjectType== "SQL_STORED_PROCEDURE" ||
                            og.ObjectType== "SQL_SCALAR_FUNCTION" ||
                            og.ObjectType== "VIEW"

                ).Select(d => new DatabaseObject
            {
                SchemaName=d.SchemaName,
                ObjectName = d.ObjectName,
                ObjectType=d.ObjectType switch
               {
                   "SQL_STORED_PROCEDURE"=> "StoredProcedure",
                   "SQL_SCALAR_FUNCTION" => "UserDefinedFunction",
                   "VIEW"=> "View",
                   _ => "Unknown"
               }
            });
            return result;
        }

        public string GetConnectionString()
        {
            return _connectionString;
        }

        #region old
        public async Task<IReadOnlyList<DatabaseObjectDto>>
            GetDatabaseObjectsAsync_old(
                string connectionString,
                //string databaseName,
                CancellationToken cancellationToken = default)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(connectionString);
            //ArgumentException.ThrowIfNullOrWhiteSpace(databaseName);

            var builder = new SqlConnectionStringBuilder(connectionString)
            {
                //InitialCatalog = databaseName,
                ConnectTimeout = 15,
                ApplicationName = "TableSync"
            };

            var result = new List<DatabaseObjectDto>();

            await using var connection =
                new SqlConnection(builder.ConnectionString);

            await connection.OpenAsync(cancellationToken);

            await using var command =
                new SqlCommand(InventoryQuery, connection)
                {
                    CommandTimeout = CommandTimeoutSeconds
                };

            await using var reader =
                await command.ExecuteReaderAsync(cancellationToken);

            while (await reader.ReadAsync(cancellationToken))
            {
                result.Add(new DatabaseObjectDto
                {
                    Category = reader.GetString(0),
                    ObjectType = reader.GetString(1),

                    SchemaName = reader.IsDBNull(2)
                        ? null
                        : reader.GetString(2),

                    ObjectName = reader.GetString(3),

                    ParentObjectName = reader.IsDBNull(4)
                        ? null
                        : reader.GetString(4),

                    Details = reader.IsDBNull(5)
                        ? null
                        : reader.GetString(5)
                });
            }

            return result;
        }
        #endregion

        private DatabaseInventoryDto CreateInventory(
        string databaseName,
        IReadOnlyList<DatabaseObjectDto> objects)
        {
            var groups = objects
                .GroupBy(x => new
                {
                    x.Category,
                    x.ObjectType
                })
                .OrderBy(x => x.Key.Category)
                .ThenBy(x => x.Key.ObjectType)
                .Select(group => new ObjectTypeGroupDto
                {
                    Category = group.Key.Category,
                    ObjectType = group.Key.ObjectType,
                    Count = group.Count(),

                    Objects = group
                        .OrderBy(x => x.SchemaName)
                        .ThenBy(x => x.ObjectName)
                        .ToList()
                })
                .ToList();

            return new DatabaseInventoryDto
            {
                DatabaseName = databaseName,
                GeneratedAtUtc = DateTime.UtcNow,
                TotalObjects = objects.Count,
                ObjectGroups = groups
            };
        }

        public static DatabaseInventoryDto GroupObjectsByType(
    string databaseName,
    IReadOnlyList<DatabaseObjectDto> objects)
        {
            var groups = objects
                .GroupBy(x => x.ObjectType)
                .OrderBy(x => x.Key)
                .Select(group => new ObjectTypeGroupDto
                {
                    ObjectType = group.Key,
                    Count = group.Count(),

                    Objects = group
                        .OrderBy(x => x.SchemaName)
                        .ThenBy(x => x.ObjectName)
                        .ToList()
                })
                .ToList();

            return new DatabaseInventoryDto
            {
                DatabaseName = databaseName,
                TotalObjects = objects.Count,
                ObjectGroups = groups
            };
        }

        private static string GetDatabaseObjectsQuery()
        {
            return """
            ;WITH Inventory AS
            (
                /* 1. Schema-scoped objects:
                   Tables, views, procedures, functions,
                   synonyms, and schema-scoped triggers. */

                SELECT
                    CAST(N'SCHEMA_OBJECT' AS NVARCHAR(50)) AS Category,

                    CAST(o.type_desc AS NVARCHAR(128)) AS ObjectType,

                    CAST(s.name AS NVARCHAR(128)) AS SchemaName,

                    CAST(o.name AS NVARCHAR(128)) AS ObjectName,

                    CAST(
                        CASE
                            WHEN o.parent_object_id <> 0
                            THEN
                                OBJECT_SCHEMA_NAME(o.parent_object_id)
                                + N'.' +
                                OBJECT_NAME(o.parent_object_id)
                            ELSE NULL
                        END
                        AS NVARCHAR(517)
                    ) AS ParentObjectName,

                    CAST(
                        CONCAT(
                            N'CreateDate=', o.create_date,
                            N'; ModifyDate=', o.modify_date
                        )
                        AS NVARCHAR(MAX)
                    ) AS Details,

                    CASE
                        WHEN o.type = 'U'
                        THEN
                        (
                            SELECT COUNT(*)
                            FROM sys.columns AS c
                            WHERE c.object_id = o.object_id
                        )
                        ELSE NULL
                    END AS TotalColumns,

                    CASE
                        WHEN o.type = 'U'
                        THEN
                        (
                            SELECT
                                N'[' +
                                COALESCE(
                                    STUFF(
                                        (
                                            SELECT
                                                N',' +
                                                N'"' +
                                                STRING_ESCAPE(c.name, 'json') +
                                                N'"'
                                            FROM sys.columns AS c
                                            WHERE c.object_id = o.object_id
                                            ORDER BY c.column_id
                                            FOR XML PATH(''), TYPE
                                        ).value('.', 'NVARCHAR(MAX)'),
                                        1,
                                        1,
                                        N''
                                    ),
                                    N''
                                ) +
                                N']'
                        )
                        ELSE NULL
                    END AS ColumnNamesJson

                FROM sys.objects AS o

                INNER JOIN sys.schemas AS s
                    ON s.schema_id = o.schema_id

                WHERE o.is_ms_shipped = 0


                UNION ALL


                /* 2. Database-level DDL triggers */

                SELECT
                    CAST(N'DATABASE_TRIGGER' AS NVARCHAR(50)),
                    CAST(N'DATABASE_DDL_TRIGGER' AS NVARCHAR(128)),
                    CAST(NULL AS NVARCHAR(128)),
                    CAST(t.name AS NVARCHAR(128)),
                    CAST(NULL AS NVARCHAR(517)),
                    CAST(
                        CONCAT(
                            N'IsDisabled=', t.is_disabled
                        )
                        AS NVARCHAR(MAX)
                    ),
                    CAST(NULL AS INT),
                    CAST(NULL AS NVARCHAR(MAX))

                FROM sys.triggers AS t

                WHERE t.parent_class = 0


                UNION ALL


                /* 3. Database schemas */

                SELECT
                    CAST(N'SCHEMA' AS NVARCHAR(50)),
                    CAST(N'SCHEMA' AS NVARCHAR(128)),
                    CAST(NULL AS NVARCHAR(128)),
                    CAST(s.name AS NVARCHAR(128)),
                    CAST(NULL AS NVARCHAR(517)),
                    CAST(
                        CONCAT(
                            N'SchemaId=', s.schema_id
                        )
                        AS NVARCHAR(MAX)
                    ),
                    CAST(NULL AS INT),
                    CAST(NULL AS NVARCHAR(MAX))

                FROM sys.schemas AS s

                WHERE s.name NOT IN (N'sys', N'INFORMATION_SCHEMA')


                UNION ALL


                /* 4. Indexes */

                SELECT
                    CAST(N'INDEX' AS NVARCHAR(50)),
                    CAST(i.type_desc AS NVARCHAR(128)),
                    CAST(s.name AS NVARCHAR(128)),
                    CAST(i.name AS NVARCHAR(128)),
                    CAST(o.name AS NVARCHAR(517)),
                    CAST(
                        CONCAT(
                            N'IsUnique=', i.is_unique,
                            N'; IsPrimaryKey=', i.is_primary_key,
                            N'; IsUniqueConstraint=', i.is_unique_constraint,
                            N'; IsDisabled=', i.is_disabled
                        )
                        AS NVARCHAR(MAX)
                    ),
                    CAST(NULL AS INT),
                    CAST(NULL AS NVARCHAR(MAX))

                FROM sys.indexes AS i

                INNER JOIN sys.objects AS o
                    ON o.object_id = i.object_id

                INNER JOIN sys.schemas AS s
                    ON s.schema_id = o.schema_id

                WHERE i.index_id > 0
                  AND i.is_hypothetical = 0
                  AND o.is_ms_shipped = 0
                  AND i.name IS NOT NULL


                UNION ALL


                /* 5. Statistics */

                SELECT
                    CAST(N'STATISTICS' AS NVARCHAR(50)),
                    CAST(N'STATISTICS' AS NVARCHAR(128)),
                    CAST(s.name AS NVARCHAR(128)),
                    CAST(st.name AS NVARCHAR(128)),
                    CAST(o.name AS NVARCHAR(517)),
                    CAST(
                        CONCAT(
                            N'AutoCreated=', st.auto_created,
                            N'; UserCreated=', st.user_created,
                            N'; NoRecompute=', st.no_recompute
                        )
                        AS NVARCHAR(MAX)
                    ),
                    CAST(NULL AS INT),
                    CAST(NULL AS NVARCHAR(MAX))

                FROM sys.stats AS st

                INNER JOIN sys.objects AS o
                    ON o.object_id = st.object_id

                INNER JOIN sys.schemas AS s
                    ON s.schema_id = o.schema_id

                WHERE o.is_ms_shipped = 0


                UNION ALL


                /* 6. Database principals */

                SELECT
                    CAST(N'DATABASE_PRINCIPAL' AS NVARCHAR(50)),
                    CAST(dp.type_desc AS NVARCHAR(128)),
                    CAST(NULL AS NVARCHAR(128)),
                    CAST(dp.name AS NVARCHAR(128)),
                    CAST(NULL AS NVARCHAR(517)),
                     CONCAT(
                         'AuthenticationType=',
                         dp.authentication_type_desc COLLATE DATABASE_DEFAULT,
                         '; DefaultSchema=',
                         COALESCE(
                             dp.default_schema_name COLLATE DATABASE_DEFAULT,
                             ''
                         )
                        ),
                    CAST(NULL AS INT),
                    CAST(NULL AS NVARCHAR(MAX))

                FROM sys.database_principals AS dp

                WHERE dp.principal_id > 4
                  AND dp.type IN ('S', 'U', 'G', 'R', 'A', 'E', 'X')


                UNION ALL


                /* 7. User-defined data types */

                SELECT
                    CAST(N'USER_DEFINED_TYPE' AS NVARCHAR(50)),
                    CAST(
                        CASE
                            WHEN t.is_table_type = 1
                                THEN N'TABLE_TYPE'
                            WHEN t.is_assembly_type = 1
                                THEN N'CLR_TYPE'
                            ELSE N'ALIAS_TYPE'
                        END
                        AS NVARCHAR(128)
                    ),
                    CAST(s.name AS NVARCHAR(128)),
                    CAST(t.name AS NVARCHAR(128)),
                    CAST(NULL AS NVARCHAR(517)),
                    CAST(
                        CONCAT(
                            N'IsUserDefined=', t.is_user_defined,
                            N'; IsTableType=', t.is_table_type
                        )
                        AS NVARCHAR(MAX)
                    ),
                    CAST(NULL AS INT),
                    CAST(NULL AS NVARCHAR(MAX))

                FROM sys.types AS t

                INNER JOIN sys.schemas AS s
                    ON s.schema_id = t.schema_id

                WHERE t.is_user_defined = 1


                UNION ALL


                /* 8. Assemblies */

                SELECT
                    CAST(N'ASSEMBLY' AS NVARCHAR(50)),
                    CAST(N'ASSEMBLY' AS NVARCHAR(128)),
                    CAST(NULL AS NVARCHAR(128)),
                    CAST(a.name AS NVARCHAR(128)),
                    CAST(NULL AS NVARCHAR(517)),
                    CAST(
                        CONCAT(
                            N'PermissionSet=', a.permission_set_desc
                        )
                        AS NVARCHAR(MAX)
                    ),
                    CAST(NULL AS INT),
                    CAST(NULL AS NVARCHAR(MAX))

                FROM sys.assemblies AS a

                WHERE a.is_user_defined = 1


                UNION ALL


                /* 9. Certificates */

                SELECT
                    CAST(N'CERTIFICATE' AS NVARCHAR(50)),
                    CAST(N'CERTIFICATE' AS NVARCHAR(128)),
                    CAST(NULL AS NVARCHAR(128)),
                    CAST(c.name AS NVARCHAR(128)),
                    CAST(NULL AS NVARCHAR(517)),
                    CAST(
                        CONCAT(
                            N'CertificateId=', c.certificate_id
                        )
                        AS NVARCHAR(MAX)
                    ),
                    CAST(NULL AS INT),
                    CAST(NULL AS NVARCHAR(MAX))

                FROM sys.certificates AS c


                UNION ALL


                /* 10. Symmetric keys */

                SELECT
                    CAST(N'SYMMETRIC_KEY' AS NVARCHAR(50)),
                    CAST(N'SYMMETRIC_KEY' AS NVARCHAR(128)),
                    CAST(NULL AS NVARCHAR(128)),
                    CAST(k.name AS NVARCHAR(128)),
                    CAST(NULL AS NVARCHAR(517)),
                    CAST(
                        CONCAT(
                            N'Algorithm=', k.algorithm_desc
                        )
                        AS NVARCHAR(MAX)
                    ),
                    CAST(NULL AS INT),
                    CAST(NULL AS NVARCHAR(MAX))

                FROM sys.symmetric_keys AS k


                UNION ALL


                /* 11. Partition functions */

                SELECT
                    CAST(N'PARTITION_FUNCTION' AS NVARCHAR(50)),
                    CAST(N'PARTITION_FUNCTION' AS NVARCHAR(128)),
                    CAST(NULL AS NVARCHAR(128)),
                    CAST(pf.name AS NVARCHAR(128)),
                    CAST(NULL AS NVARCHAR(517)),
                    CAST(
                        CONCAT(
                            N'FunctionId=', pf.function_id,
                            N'; BoundaryOnRight=', pf.boundary_value_on_right
                        )
                        AS NVARCHAR(MAX)
                    ),
                    CAST(NULL AS INT),
                    CAST(NULL AS NVARCHAR(MAX))

                FROM sys.partition_functions AS pf


                UNION ALL


                /* 12. Partition schemes */

                SELECT
                    CAST(N'PARTITION_SCHEME' AS NVARCHAR(50)),
                    CAST(N'PARTITION_SCHEME' AS NVARCHAR(128)),
                    CAST(NULL AS NVARCHAR(128)),
                    CAST(ps.name AS NVARCHAR(128)),
                    CAST(NULL AS NVARCHAR(517)),
                    CAST(
                        CONCAT(
                            N'SchemeId=', ps.data_space_id
                        )
                        AS NVARCHAR(MAX)
                    ),
                    CAST(NULL AS INT),
                    CAST(NULL AS NVARCHAR(MAX))

                FROM sys.partition_schemes AS ps
            )

            SELECT
                Category,
                ObjectType,
                SchemaName,
                ObjectName,
                ParentObjectName,
                Details,
                TotalColumns,
                ColumnNamesJson

            FROM Inventory

            ORDER BY
                Category,
                ObjectType,
                SchemaName,
                ObjectName;
            """;
        }
    }
}
