using Microsoft.Data.SqlClient;
using Microsoft.SqlServer.Management.Common;
using Microsoft.SqlServer.Management.Smo;
using TableSync.Models.DTOs;

namespace TableSync.Services.Ignore
{
    public sealed class DatabaseScriptService 
    {
        private readonly string _connectionString;

        public DatabaseScriptService(IConfiguration configuration)
        {
            _connectionString =
                configuration.GetConnectionString("DevConnection")
                ?? throw new InvalidOperationException(
                    "SQL Server connection string is missing.");
        }

        //not working
        public DatabaseScriptResult GetObjectScript(
            DatabaseScriptRequest request)
        {
            ValidateRequest(request);

            var result = new DatabaseScriptResult
            {
                DatabaseName = request.DatabaseName,
                Category = request.Category,
                ObjectType = request.ObjectType,
                SchemaName = request.SchemaName,
                ObjectName = request.ObjectName,
                ParentObjectName = request.ParentObjectName
            };

            try
            {
                // Set the requested database.
                var builder =
                    new SqlConnectionStringBuilder(_connectionString)
                    {
                        InitialCatalog = request.DatabaseName
                    };

                using var sqlConnection =
                    new SqlConnection(builder.ConnectionString);

                sqlConnection.Open();

                // Create SMO connection using the SQL connection.
                var serverConnection =
                    new ServerConnection(sqlConnection);

                var server = new Server(serverConnection);

                var database =
                    server.Databases[request.DatabaseName];

                if (database == null)
                {
                    throw new InvalidOperationException(
                        $"Database '{request.DatabaseName}' was not found.");
                }

                // Resolve the requested object.
                SqlSmoObject? smoObject =
                    ResolveObject(database, request);

                if (smoObject == null)
                {
                    throw new InvalidOperationException(
                        $"Object '{request.ObjectName}' was not found.");
                }

                // Configure SMO scripting.
                var scripter = new Scripter(server);

                scripter.Options.ScriptSchema = true;
                scripter.Options.ScriptData = false;
                scripter.Options.ScriptBatchTerminator = true;

                scripter.Options.Indexes = true;
                scripter.Options.DriAll = true;
                scripter.Options.Triggers = true;
                scripter.Options.Statistics = true;

                scripter.Options.WithDependencies = false;

                // CREATE OR ALTER is supported only by certain
                // object types and SQL Server target versions.
                scripter.Options.ScriptForCreateOrAlter =
                    request.UseCreateOrAlter;

                // Generate the SQL script.
                var scripts = scripter.Script(
                    new[] { smoObject.Urn });

                var scriptBuilder =
                    new System.Text.StringBuilder();

                foreach (string script in scripts)
                {
                    scriptBuilder.AppendLine(script);
                }

                result.Script = scriptBuilder.ToString();

                result.ScriptType =
                    request.UseCreateOrAlter
                        ? "CREATE_OR_ALTER_WHERE_SUPPORTED"
                        : "CREATE";

                result.IsSupported = true;

                result.Message = "Script generated successfully.";

                return result;
            }
            catch (Exception ex)
            {
                result.IsSupported = false;
                result.Script = null;
                result.Message = ex.Message;

                return result;
            }
        }

        private static SqlSmoObject? ResolveObject(
            Database database,
            DatabaseScriptRequest request)
        {
            string category = request.Category.ToUpperInvariant();

            string objectType = request.ObjectType.ToUpperInvariant();

            string objectName = request.ObjectName;

            string schemaName = request.SchemaName ?? "dbo";

            switch (category)
            {
                // -------------------------------------------------
                // 1. SCHEMA_OBJECT
                // -------------------------------------------------

                case "SCHEMA_OBJECT":

                    switch (objectType)
                    {
                        // User table
                        case "USER_TABLE":
                            return database.Tables[
                                objectName, schemaName];

                        // View
                        case "VIEW":
                            return database.Views[
                                objectName, schemaName];

                        // Stored procedures
                        case "SQL_STORED_PROCEDURE":
                        case "CLR_STORED_PROCEDURE":
                            return database.StoredProcedures[
                                objectName, schemaName];

                        // Functions
                        case "SQL_SCALAR_FUNCTION":
                        case "SQL_INLINE_TABLE_VALUED_FUNCTION":
                        case "SQL_TABLE_VALUED_FUNCTION":
                        case "CLR_SCALAR_FUNCTION":
                        case "CLR_TABLE_VALUED_FUNCTION":
                            return database.UserDefinedFunctions[
                                objectName, schemaName];

                        // Synonyms
                        case "SYNONYM":
                            return database.Synonyms[
                                objectName, schemaName];

                        // Table-level trigger
                        case "SQL_TRIGGER":
                        case "CLR_TRIGGER":
                            {
                                var parentTable =
                                    GetParentTable(database, request);

                                return parentTable.Triggers[objectName];
                            }

                        default:
                            throw new NotSupportedException(
                                $"SCHEMA_OBJECT type '{objectType}' " +
                                "is not supported.");
                    }

                // -------------------------------------------------
                // 2. DATABASE_TRIGGER
                // -------------------------------------------------

                case "DATABASE_TRIGGER":

                    return database.Triggers[objectName];

                // -------------------------------------------------
                // 3. SCHEMA
                // -------------------------------------------------

                case "SCHEMA":

                    return database.Schemas[objectName];

                // -------------------------------------------------
                // 4. INDEX
                // -------------------------------------------------

                case "INDEX":
                    {
                        var parentTable =
                            GetParentTable(database, request);

                        return parentTable.Indexes[objectName];
                    }

                // -------------------------------------------------
                // 5. STATISTICS
                // -------------------------------------------------

                case "STATISTICS":
                    {
                        var parentTable =
                            GetParentTable(database, request);

                        return parentTable.Statistics[objectName];
                    }

                // -------------------------------------------------
                // 6. DATABASE_PRINCIPAL
                // -------------------------------------------------

                case "DATABASE_PRINCIPAL":

                    switch (objectType)
                    {
                        case "SQL_USER":
                        case "WINDOWS_USER":
                        case "WINDOWS_GROUP":
                        case "EXTERNAL_USER":
                        case "EXTERNAL_GROUP":
                            return database.Users[objectName];

                        case "DATABASE_ROLE":
                            return database.Roles[objectName];

                        case "APPLICATION_ROLE":
                            return database.ApplicationRoles[objectName];

                        default:
                            throw new NotSupportedException(
                                $"Database principal type '{objectType}' " +
                                "is not supported.");
                    }

                // -------------------------------------------------
                // 7. USER_DEFINED_TYPE
                // -------------------------------------------------

                case "USER_DEFINED_TYPE":

                    switch (objectType)
                    {
                        case "ALIAS_TYPE":
                            return database.UserDefinedDataTypes[
                                objectName, schemaName];

                        case "TABLE_TYPE":
                            return database.UserDefinedTableTypes[
                                objectName, schemaName];

                        case "CLR_TYPE":
                            return database.UserDefinedTypes[
                                objectName, schemaName];

                        default:
                            throw new NotSupportedException(
                                $"User-defined type '{objectType}' " +
                                "is not supported.");
                    }

                // -------------------------------------------------
                // 8. ASSEMBLY
                // -------------------------------------------------

                case "ASSEMBLY":

                    return database.Assemblies[objectName];

                // -------------------------------------------------
                // 9. CERTIFICATE
                // -------------------------------------------------

                case "CERTIFICATE":

                    return database.Certificates[objectName];

                // -------------------------------------------------
                // 10. SYMMETRIC_KEY
                // -------------------------------------------------

                case "SYMMETRIC_KEY":

                    return database.SymmetricKeys[objectName];

                // -------------------------------------------------
                // 11. PARTITION_FUNCTION
                // -------------------------------------------------

                case "PARTITION_FUNCTION":

                    return database.PartitionFunctions[objectName];

                // -------------------------------------------------
                // 12. PARTITION_SCHEME
                // -------------------------------------------------

                case "PARTITION_SCHEME":

                    return database.PartitionSchemes[objectName];

                default:

                    throw new NotSupportedException(
                        $"Category '{category}' is not supported.");
            }
        }

        private static Table GetParentTable(
            Database database,
            DatabaseScriptRequest request)
        {
            if (string.IsNullOrWhiteSpace(request.ParentObjectName))
            {
                throw new ArgumentException(
                    "ParentObjectName is required for indexes, " +
                    "statistics and table-level triggers.");
            }

            // Inventory stores parent as SchemaName.ObjectName.
            // Split at the first dot.
            int separator = request.ParentObjectName.IndexOf('.');

            if (separator <= 0 ||
                separator == request.ParentObjectName.Length - 1)
            {
                throw new ArgumentException(
                    "ParentObjectName must be in schema.table format.");
            }

            string parentSchema =
                request.ParentObjectName[..separator];

            string parentName =
                request.ParentObjectName[(separator + 1)..];

            var table = database.Tables[
                parentName, parentSchema];

            return table ?? throw new InvalidOperationException(
                $"Parent table '{request.ParentObjectName}' was not found.");
        }

        private static void ValidateRequest(
            DatabaseScriptRequest request)
        {
            if (string.IsNullOrWhiteSpace(request.DatabaseName))
                throw new ArgumentException("DatabaseName is required.");

            if (string.IsNullOrWhiteSpace(request.Category))
                throw new ArgumentException("Category is required.");

            if (string.IsNullOrWhiteSpace(request.ObjectType))
                throw new ArgumentException("ObjectType is required.");

            if (string.IsNullOrWhiteSpace(request.ObjectName))
                throw new ArgumentException("ObjectName is required.");
        }
    }
}
