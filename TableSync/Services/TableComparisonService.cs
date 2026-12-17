using Microsoft.Data.SqlClient;
using Microsoft.SqlServer.Dac;
using Microsoft.SqlServer.Dac.Compare;
using Microsoft.SqlServer.Dac.Model;
using Microsoft.SqlServer.TransactSql.ScriptDom;
using System.Text;

namespace TableSync.Services
{
    public sealed class TableComparisonService
    {
        private readonly string _connectionString;

        /// <summary>
        /// 
        /// </summary>
        /// <param name="configuration">DevConnection establish default</param>
        /// <exception cref="InvalidOperationException"></exception>
        public TableComparisonService(IConfiguration configuration)
        {
            _connectionString = configuration.GetConnectionString("DevConnection")
               ?? throw new InvalidOperationException("DevConnection not found.");
        }
        public TableComparisonService(string connectionString)
        {
            _connectionString = connectionString
               ?? throw new InvalidOperationException("connectionString not found.");
        }

        //this method not working properly
        public async Task<string> CompareTableAsync(
            string prodConnectionString,
            string devConnectionString,
            string schemaName,
            string tableName,
            string outputDirectory,
            CancellationToken cancellationToken = default)
        {
            // 1. Configure database endpoints.
            var source = new SchemaCompareDatabaseEndpoint(
                prodConnectionString);

            var target = new SchemaCompareDatabaseEndpoint(
                devConnectionString);

            // 2. Configure comparison.
            var comparison = new SchemaComparison(
                source,
                target);

            // IMPORTANT:
            // Exclude every object type except Tables.
            // This prevents comparison of stored procedures,
            // views, scalar functions, table-valued functions, etc.

            comparison.Options = new DacDeployOptions
            {
                // Compare table objects only
        //        ExcludeObjectTypes = Enum.GetValues<ObjectType>()
        //.Where(x => x != ObjectType.Tables)
        //.ToArray(),

                // Do not generate stored procedure refresh statements
                ScriptRefreshModule = false,

                // Production safety
                BlockOnPossibleDataLoss = true,

                // Avoid unrelated database-level changes
                ScriptDatabaseOptions = false,
                ScriptDatabaseCompatibility = false,
                ScriptDatabaseCollation = false,
                ScriptDeployStateChecks = false
            };

            // 3. Compare PROD against DEV.
            var result = await Task.Run(
                () => comparison.Compare(cancellationToken),
                cancellationToken);

            if (!result.IsValid)
            {
                var errors = string.Join(
                    Environment.NewLine,
                    result.GetErrors().Select(x => x.Message));

                throw new InvalidOperationException(
                    $"Schema comparison failed:{Environment.NewLine}{errors}");
            }

            // 4. Exclude all tables except the selected table.
            var differences = result.Differences.ToList();

            bool selectedTableFound = differences.Any(
                x => ContainsSelectedTable(
                    x,
                    schemaName,
                    tableName));

            if (!selectedTableFound)
                return "No changes found for the selected table.";

            foreach (var difference in differences)
            {
                if (ContainsSelectedTable(
                    difference,
                    schemaName,
                    tableName))
                {
                    continue;
                }

                if (!difference.Included)
                    continue;

                if (!difference.IsExcludable)
                {
                    throw new InvalidOperationException(
                        $"Cannot exclude unrelated table difference: " +
                        difference.Name);
                }

                
                   bool excluded=result.Exclude(difference);
                

                if (!excluded)
                {
                    throw new InvalidOperationException(
                        $"DacFx could not exclude: {difference.Name}");
                }
            }

            // 5. Verify remaining differences.
            var remaining = result.Differences
                .Where(x =>
                    x.Included &&
                    !ContainsSelectedTable(
                        x,
                        schemaName,
                        tableName))
                .ToList();

            if (remaining.Count > 0 && remaining.Where(r=>r.Name=="Table").ToList().Count==0)
            {
                throw new InvalidOperationException(
                    "Unrelated table differences are still included: " +
                    string.Join(", ", remaining.Select(x => x.Name)));
            }

            // 6. Generate SQL.
            var databaseName =
                new SqlConnectionStringBuilder(
                    devConnectionString).InitialCatalog;

            var scriptResult = await Task.Run(
                () => result.GenerateScript(
                    databaseName,
                    cancellationToken),
                cancellationToken);

            //string script = scriptResult.Script;
            string generatedScript = scriptResult.Script;

            // Extract only ALTER TABLE statements.
            string script = $"USE [{databaseName}]\nGO\n{ExtractTableChanges(generatedScript)}";

            if (string.IsNullOrWhiteSpace(script))
                return "No changes found.";

            // 7. Save output.
            Directory.CreateDirectory(outputDirectory);

            string filePath = Path.Combine(
                outputDirectory,
                $"{schemaName}_{tableName}_Changes_" +
                $"{DateTime.Now:yyyyMMdd_HHmmss}.sql");

            await File.WriteAllTextAsync(
                filePath,
                script,
                cancellationToken);

            return filePath;
        }

        //working
        public async Task<List<string>> CompareTablesAsync(
          string prodConnectionString,
          string outputDirectory, string? devConnectionString=null,
          CancellationToken cancellationToken = default)
        {
            if (string.IsNullOrWhiteSpace(devConnectionString))
            {
                devConnectionString = _connectionString;
            }
            // 1. Configure database endpoints.
            var source = new SchemaCompareDatabaseEndpoint(
                devConnectionString);

            var target = new SchemaCompareDatabaseEndpoint(
                prodConnectionString);

            //Note: for Comparing Source=DEV & Target=PROD, take only Source changed scripts

            // 2. Configure comparison.
            var comparison = new SchemaComparison(
                target, //(for taking this script)
                source
                );

            // IMPORTANT:
            // Exclude every object type except Tables.
            // This prevents comparison of stored procedures,
            // views, scalar functions, table-valued functions, etc.
            comparison.Options = new DacDeployOptions
            {
                // Compare table objects only
                ExcludeObjectTypes = Enum.GetValues<ObjectType>()
        .Where(x => x != ObjectType.Tables)
        .ToArray(),

                // Do not generate stored procedure refresh statements
                ScriptRefreshModule = false,

                // Production safety
                BlockOnPossibleDataLoss = true,

                // Avoid unrelated database-level changes
                ScriptDatabaseOptions = false,
                ScriptDatabaseCompatibility = false,
                ScriptDatabaseCollation = false,
                ScriptDeployStateChecks = false
            };

            // 3. Compare PROD against DEV.
            var result = await Task.Run(
                () => comparison.Compare(cancellationToken),
                cancellationToken);

            if (!result.IsValid)
            {
                var errors = string.Join(
                    Environment.NewLine,
                    result.GetErrors().Select(x => x.Message));

                throw new InvalidOperationException(
                    $"Schema comparison failed:{Environment.NewLine}{errors}");
            }

            // 4. Exclude all except tables
            var differences = result.Differences.Where(d => d.Name == "Table").ToList();

            // 5. Generate SQL
            var databaseName =
                new SqlConnectionStringBuilder(
                    devConnectionString).InitialCatalog;

            var scriptResult = await Task.Run(
                () => result.GenerateScript(
                    databaseName,
                    cancellationToken),
                cancellationToken);
            string res = ExtractTableChanges(scriptResult.Script);
            //6.extract each table schemas into individual files
            List<string> filePaths = await GenerateTableScriptsAsync(res, databaseName, outputDirectory);

            return filePaths;
        }

        private static bool ContainsSelectedTable(
            SchemaDifference difference,
            string schemaName,
            string tableName)
        {
            if (IsSelectedTable(
                difference.SourceObject,
                schemaName,
                tableName)
                ||
                IsSelectedTable(
                difference.TargetObject,
                schemaName,
                tableName))
            {
                return true;
            }

            return difference.Children.Any(
                child => ContainsSelectedTable(
                    child,
                    schemaName,
                    tableName));
        }

        private static bool IsSelectedTable(
            TSqlObject? sqlObject,
            string schemaName,
            string tableName)
        {
            if (sqlObject == null)
                return false;

            if (sqlObject.ObjectType.Name != "Table")
                return false;

            var parts = sqlObject.Name.Parts;

            return parts.Count >= 2
                && string.Equals(
                    parts[^2],
                    schemaName,
                    StringComparison.OrdinalIgnoreCase)
                && string.Equals(
                    parts[^1],
                    tableName,
                    StringComparison.OrdinalIgnoreCase);
        }

        private static string ExtractTableChanges(string generatedScript)
        {
            // Remove SQLCMD directives and variable-based USE statements.
            var cleanedLines = generatedScript
                .Split(new[] { "\r\n", "\n" }, StringSplitOptions.None)
                .Where(line =>
                {
                    var trimmed = line.Trim();

                    return !trimmed.StartsWith(":") &&
                           !trimmed.StartsWith("USE [$(DatabaseName)]",
                               StringComparison.OrdinalIgnoreCase);
                });

            var cleanedScript = string.Join(Environment.NewLine, cleanedLines);

            // Parse the SQL script.
            var parser = new TSql160Parser(true);

            IList<ParseError> errors;
            var fragment = parser.Parse(
                new StringReader(cleanedScript),
                out errors);

            if (errors.Count > 0)
            {
                throw new InvalidOperationException(
                    string.Join(Environment.NewLine,
                        errors.Select(e => e.Message)));
            }

            // Keep only ALTER TABLE statements.
            var tableChanges = fragment.ScriptTokenStream
                .Where(token => token.TokenType != TSqlTokenType.EndOfFile)
                .ToList();

            var statements = fragment as TSqlScript;

            var result = new StringBuilder();

            foreach (var batch in statements.Batches)
            {
                foreach (var statement in batch.Statements)
                {
                    if (statement is AlterTableStatement)
                    {
                        var sql = cleanedScript.Substring(
                            statement.StartOffset,
                            statement.FragmentLength);

                        result.AppendLine(sql.Trim());
                        result.AppendLine("GO");
                        result.AppendLine();
                    }
                }
            }

            return result.ToString();
        }

        private static async Task<List<string>> GenerateTableScriptsAsync(
    string generatedScript,string dbName,
    string outputDirectory)
        {
            Directory.CreateDirectory(outputDirectory);

            var parser = new TSql160Parser(true);

            IList<ParseError> errors;

            var fragment = parser.Parse(
                new StringReader(generatedScript),
                out errors);

            if (errors.Count > 0)
            {
                throw new InvalidOperationException(
                    string.Join(Environment.NewLine,
                        errors.Select(e => e.Message)));
            }

            var parsedScript = (TSqlScript)fragment;

            var tableScripts = new Dictionary<string, StringBuilder>(
                StringComparer.OrdinalIgnoreCase);

            foreach (var batch in parsedScript.Batches)
            {
                foreach (var statement in batch.Statements)
                {
                    // Extract only table modification statements.
                    if (statement is not AlterTableStatement alterTable)
                        continue;

                    var identifiers = alterTable.SchemaObjectName.Identifiers;

                    string tableName = identifiers[^1].Value;

                    string schemaName = identifiers.Count >= 2
                        ? identifiers[^2].Value
                        : "dbo";

                    string key = $"{schemaName}.{tableName}";

                    if (!tableScripts.TryGetValue(key, out var builder))
                    {
                        builder = new StringBuilder();
                        tableScripts[key] = builder;
                    }

                    string sql = generatedScript.Substring(
                        statement.StartOffset,
                        statement.FragmentLength);

                    builder.AppendLine(sql.Trim());
                    builder.AppendLine("GO");
                    builder.AppendLine();
                }
            }
            List<string> filePaths= new List<string>();
            // Create one SQL file for each changed table.
            foreach (var item in tableScripts)
            {
                string safeFileName = string.Join(
                    "_",
                    item.Key.Split('.').Select(SanitizeFileName));

                string filePath = Path.Combine(
                    outputDirectory,
                    $"{safeFileName}_changes_{DateTime.Now.ToString("yyyyMMddHHmmss")}.sql");
                string content = $"USE [{dbName}]\nGO\n{item.Value}";
                await File.WriteAllTextAsync(
                    filePath, content
                    );
                filePaths.Add(filePath);
            }
            return filePaths;
        }

        private static string SanitizeFileName(string value)
        {
            foreach (char c in Path.GetInvalidFileNameChars())
                value = value.Replace(c, '_');

            return value;
        }

        public string GetConnectionString()
        {
            return _connectionString;
        }
    }
}
