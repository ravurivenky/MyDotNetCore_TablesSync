using Microsoft.Data.SqlClient;
using Microsoft.SqlServer.Dac.Compare;
using Microsoft.SqlServer.Management.Common;
using Microsoft.SqlServer.Management.Sdk.Sfc;
using Microsoft.SqlServer.Management.Smo;
using System.Collections.Concurrent;
using System.Collections.Specialized;
using System.Data;
using System.Diagnostics;
using System.Reflection;
using System.Text;
using System.Text.RegularExpressions;
using TableSync.Models;
using TableSync.Models.DTOs;
using TableSync.Services;

namespace TablesSync.Services
{
    public class SQLObjectsScriptsService
    {
        private readonly string _connectionString;
        private readonly int _maxParallelism;
        private readonly TableHierarchyService _tableHierarchy;

        /// <summary>
        /// 
        /// </summary>
        /// <param name="configuration">DevConnection establish default</param>
        /// <param name="maxParallelism"></param>
        /// <exception cref="InvalidOperationException"></exception>
        public SQLObjectsScriptsService(IConfiguration configuration, TableHierarchyService tableHierarchyService, int maxParallelism=2)
        {
            _connectionString = configuration.GetConnectionString("DevConnection")
                ?? throw new InvalidOperationException("DevConnection not found.");
            _maxParallelism = Math.Clamp(maxParallelism, 1, 4);
            _tableHierarchy= tableHierarchyService;
        }
        public SQLObjectsScriptsService(string connectionString, TableHierarchyService tableHierarchyService, int maxParallelism = 2)
        {
            _connectionString = connectionString
                ?? throw new InvalidOperationException("connectionString not found.");
            _maxParallelism = Math.Clamp(maxParallelism, 1, 4);
            _tableHierarchy = tableHierarchyService;
        }

        // =========================================================
        // 1. MAIN ASYNCHRONOUS EXPORT METHOD
        // =========================================================
        public async Task<ScriptExportResult> GenerateDatabaseScriptsAsync(
            string databaseName,
            string outputFolder,
            string? connectionString=null,
            CancellationToken cancellationToken = default)
        {
            var stopwatch = Stopwatch.StartNew();

            var result = new ScriptExportResult
            {
                DatabaseName = databaseName,
                OutputFolder = outputFolder
            };

            var errors = new ConcurrentBag<string>();

            int successCount = 0;
            int failedCount = 0;

            if(string.IsNullOrWhiteSpace(connectionString))
            {
                connectionString=_connectionString;
            }

            try
            {
                Directory.CreateDirectory(outputFolder);

                Console.WriteLine("Connecting to SQL Server...");

                // Get object metadata asynchronously.
                List<Urn> objects = await UtilityService.GetDatabaseObjectsAsync(connectionString,
                    cancellationToken);

                // Total identified objects
                result.TotalObjects = objects.Count;

                // Count objects by type
                result.ObjectTypeCounts =
                   UtilityService.GetObjectTypeCounts(objects);

                Console.WriteLine(
                    $"Objects identified: {objects.Count}");

                // Display object type counts
                Console.WriteLine();
                Console.WriteLine("Database Object Summary");
                Console.WriteLine("----------------------");

                foreach (var item in result.ObjectTypeCounts
                             .OrderBy(x => x.Key))
                {
                    Console.WriteLine($"{item.Key,-30} : {item.Value}");
                }

                Console.WriteLine("----------------------");
                Console.WriteLine($"Total Objects : {result.TotalObjects}");
                Console.WriteLine();
                Directory.Delete(outputFolder);
                if (objects.Count > 0)
                {
                    int workerCount = Math.Min(
                        _maxParallelism,
                        objects.Count);

                    // Each worker has its own SMO connection
                    // and Scripter instance.
                    var workerTasks = Enumerable
                        .Range(0, workerCount)
                        .Select(workerId =>
                            ProcessWorkerAsync(
                                workerId,
                                workerCount,
                                objects,
                                databaseName,
                                outputFolder,
                                result,
                                errors,
                                () => Interlocked.Increment(
                                    ref successCount),
                                () => Interlocked.Increment(
                                    ref failedCount),
                                cancellationToken));

                    await Task.WhenAll(workerTasks);
                }

                result.SuccessfulObjects = successCount;
                result.FailedObjects = failedCount;

                result.Errors = errors.ToList();

                result.Success = failedCount == 0;
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception ex)
            {
                result.Errors.Add(ex.ToString());

                result.Success = false;
            }
            finally
            {
                stopwatch.Stop();

                result.ExecutionTime = stopwatch.Elapsed;
            }

            // Save export report asynchronously.
            try
            {
                await SaveReportAsync(
                    outputFolder,
                    result,
                    cancellationToken);
            }
            catch (Exception ex)
            {
                result.Errors.Add(
                    $"Report generation failed: {ex.Message}");

                result.Success = false;
            }

            return result;
        }

        // =========================================================
        // 2. PROCESS OBJECTS USING INDEPENDENT WORKERS
        // =========================================================
        private async Task ProcessWorkerAsync(
            int workerId,
            int workerCount,
            List<Urn> objects,
            string databaseName,
            string outputFolder,
            ScriptExportResult result,
            ConcurrentBag<string> errors,
            Action incrementSuccess,
            Action incrementFailure,
            CancellationToken cancellationToken)
        {
            WorkerContext worker;

            try
            {
                worker = await CreateWorkerContextAsync(
                    databaseName,
                    cancellationToken);
            }
            catch (Exception ex)
            {
                // If a worker cannot connect, mark its assigned
                // objects as failed.
                for (int i = workerId; i < objects.Count; i += workerCount)
                {
                    cancellationToken.ThrowIfCancellationRequested();

                    incrementFailure();

                    errors.Add(
                        $"{objects[i]}: Worker connection failed: {ex.Message}");
                }

                return;
            }

            using (worker)
            {
                // Each worker processes its own objects sequentially.
                // Different workers execute concurrently.
                for (int i = workerId; i < objects.Count; i += workerCount)
                {
                    cancellationToken.ThrowIfCancellationRequested();

                    Urn urn = objects[i];

                    try
                    {
                        await ScriptSingleObjectAsync(
                            worker,
                            urn,
                            databaseName,
                            outputFolder,
                            result,
                            cancellationToken);

                        incrementSuccess();
                    }
                    catch (OperationCanceledException)
                    {
                        throw;
                    }
                    catch (Exception ex)
                    {
                        incrementFailure();

                        errors.Add(
                            $"{urn}: {ex}");
                    }
                }
            }
        }

       

        // =========================================================
        // 4. CREATE WORKER CONTEXT ASYNCHRONOUSLY
        // =========================================================
        private async Task<WorkerContext> CreateWorkerContextAsync(
            string databaseName,
            CancellationToken cancellationToken)
        {
            return await Task.Run(
                () => CreateWorkerContext(databaseName),
                cancellationToken);
        }

        // SMO connection and Scripter initialization are synchronous.
        private WorkerContext CreateWorkerContext(
            string databaseName)
        {
            var connection = new ServerConnection
            {
                ConnectionString = _connectionString
            };

            try
            {
                connection.Connect();

                var server = new Server(connection);

                var scripter = new Scripter(server);

                ConfigureScriptingOptions(scripter);

                return new WorkerContext(
                    connection,
                    scripter);
            }
            catch
            {
                connection.Disconnect();
                throw;
            }
        }

        // =========================================================
        // 5. CONFIGURE SCRIPTING OPTIONS
        // =========================================================

        private static void ConfigureScriptingOptions(
            Scripter scripter)
        {
            var options = new ScriptingOptions
            {
                ScriptSchema = true,

                // Never export table data.
                ScriptData = false,

                // Primary keys, foreign keys,
                // check constraints and defaults.
                DriAll = true,

                // Include indexes.
                Indexes = true,

                // Script triggers separately.
                Triggers = true,

                SchemaQualify = true,

                SchemaQualifyForeignKeysReferences = true,

                IncludeHeaders = true,

                ScriptBatchTerminator = true,

                ExtendedProperties = true,

                // Permissions handled separately.
                Permissions = false,

                IncludeIfNotExists = false,

                // Exclude collation details.
                NoCollation = true
            };

            scripter.Options = options;
        }

        // =========================================================
        // 6. SCRIPT SINGLE OBJECT ASYNCHRONOUSLY
        // =========================================================

        private async Task ScriptSingleObjectAsync(
            WorkerContext worker,
            Urn urn,
            string databaseName,
            string outputFolder,
            ScriptExportResult result,
            CancellationToken cancellationToken)
        {
            string objectType = urn.Type;

            string objectName =UtilityService.GetAttribute(urn, "Name");

            string schemaName = UtilityService.GetAttribute(urn, "Schema");

            string typeFolder = Path.Combine(
                outputFolder,
                objectType);

            Directory.CreateDirectory(typeFolder);

            string fileName = string.IsNullOrWhiteSpace(schemaName)
                ? objectName
                : $"{schemaName}.{objectName}";

            fileName = MakeSafeFileName(fileName);

            string filePath = Path.Combine(
                typeFolder,
                fileName + ".sql");

            // SMO Script() is synchronous.
            // Execute it on a background thread.
            StringCollection scripts = await Task.Run(
                () => worker.Scripter.Script(new[] { urn }),
                cancellationToken);

            cancellationToken.ThrowIfCancellationRequested();

            if (scripts == null || scripts.Count == 0)
            {
                throw new InvalidOperationException(
                    $"No script generated for {urn}.");
            }

            string tempPath = filePath + "." +
                Guid.NewGuid().ToString("N") + ".tmp";

            try
            {
                var scriptBuilder = new StringBuilder();

                scriptBuilder.AppendLine(
                    $"-- Database: {databaseName}");

                scriptBuilder.AppendLine(
                    $"-- Object Type: {objectType}");

                scriptBuilder.AppendLine(
                    $"-- Object: {schemaName}.{objectName}");

                scriptBuilder.AppendLine();

                foreach (string script in scripts)
                {
                    if (string.IsNullOrWhiteSpace(script))
                        continue;

                    string finalScript = ConvertToCreateOrAlter(
                        script,
                        objectType);

                    scriptBuilder.AppendLine(
                        finalScript.TrimEnd());

                    string lastLine = finalScript
                        .TrimEnd()
                        .Split('\n')
                        .Last()
                        .Trim();

                    if (!lastLine.Equals(
                        "GO",
                        StringComparison.OrdinalIgnoreCase))
                    {
                        scriptBuilder.AppendLine("GO");
                    }

                    scriptBuilder.AppendLine();
                }

                cancellationToken.ThrowIfCancellationRequested();

                // Asynchronous file writing.
                await File.WriteAllTextAsync(
                    tempPath,
                    scriptBuilder.ToString(),
                    new UTF8Encoding(false),
                    cancellationToken);

                cancellationToken.ThrowIfCancellationRequested();

                // Publish the completed script.
                File.Move(
                    tempPath,
                    filePath,
                    true);

                // Record the name only after successful file creation.
                AddGeneratedName(
                    result,
                    objectType,
                    fileName);
            }
            finally
            {
                if (File.Exists(tempPath))
                {
                    File.Delete(tempPath);
                }
            }
        }

        // =========================================================
        // 7. CONVERT CREATE TO CREATE OR ALTER
        // =========================================================
        private static string ConvertToCreateOrAlter(
            string script,
            string objectType)
        {
            if (string.IsNullOrWhiteSpace(script))
                return script;

            string moduleType = null;

            if (objectType.Equals(
                "StoredProcedure",
                StringComparison.OrdinalIgnoreCase))
            {
                moduleType = @"PROCEDURE|PROC";
            }
            else if (objectType.Equals(
                "View",
                StringComparison.OrdinalIgnoreCase))
            {
                moduleType = @"VIEW";
            }
            else if (objectType.Equals(
                "UserDefinedFunction",
                StringComparison.OrdinalIgnoreCase))
            {
                moduleType = @"FUNCTION";
            }
            else if (objectType.Equals(
                "Trigger",
                StringComparison.OrdinalIgnoreCase))
            {
                moduleType = @"TRIGGER";
            }

            if (moduleType == null)
                return script;

            string pattern =
                @"(?im)^([ \t]*)(?:CREATE|ALTER)\s+" +
                @"(?:OR\s+ALTER\s+)?" +
                $@"({moduleType})\b";

            return Regex.Replace(
                script,
                pattern,
                "$1CREATE OR ALTER $2");
        }

       

        
        // =========================================================
        // 11. MAKE SAFE FILE NAME
        // =========================================================
        private static string MakeSafeFileName(string fileName)
        {
            foreach (char invalidChar in
                     Path.GetInvalidFileNameChars())
            {
                fileName = fileName.Replace(
                    invalidChar,
                    '_');
            }

            return fileName;
        }

        // =========================================================
        // 12. ADD GENERATED NAME
        // =========================================================
        private static void AddGeneratedName(
            ScriptExportResult result,
            string objectType,
            string fileName)
        {
            lock (result)
            {
                if (!result.GeneratedNames.TryGetValue(
                    objectType,
                    out var names))
                {
                    names = new List<string>();

                    result.GeneratedNames[objectType] = names;
                }

                names.Add(fileName);

                result.TotalGenerated++;
            }
        }

        // =========================================================
        // 13. SAVE REPORT ASYNCHRONOUSLY
        // =========================================================

        private static async Task SaveReportAsync(
            string outputFolder,
            ScriptExportResult result,
            CancellationToken cancellationToken)
        {
            var report = new StringBuilder();

            report.AppendLine("DATABASE SCRIPT EXPORT REPORT");
            report.AppendLine("==============================");

            report.AppendLine(
                $"Database: {result.DatabaseName}");

            report.AppendLine(
                $"Total Objects: {result.TotalObjects}");

            report.AppendLine(
                $"Total Generated: {result.TotalGenerated}");

            report.AppendLine(
                $"Successful: {result.SuccessfulObjects}");

            report.AppendLine(
                $"Failed: {result.FailedObjects}");

            report.AppendLine(
                $"Execution Time: {result.ExecutionTime}");

            report.AppendLine();
            report.AppendLine("DATABASE OBJECT SUMMARY");
            report.AppendLine("======================");

            foreach (var item in result.ObjectTypeCounts
                         .OrderBy(x => x.Key))
            {
                report.AppendLine($"{item.Key,-30} : {item.Value}");
            }

            report.AppendLine();
            report.AppendLine($"Total Objects     : {result.TotalObjects}");

            report.AppendLine($"Total Generated   : {result.TotalGenerated}");

            report.AppendLine($"Successful Objects: {result.SuccessfulObjects}");

            report.AppendLine($"Failed Objects    : {result.FailedObjects}");
            report.AppendLine();

            report.AppendLine("GENERATED OBJECTS");
            report.AppendLine("=================");

            foreach (var item in result.GeneratedNames)
            {
                report.AppendLine();
                report.AppendLine(item.Key);

                foreach (string name in item.Value)
                {
                    report.AppendLine($"  {name}");
                }
            }

            report.AppendLine();
            report.AppendLine("ERROR DETAILS");
            report.AppendLine("=============");

            foreach (string error in result.Errors)
            {
                report.AppendLine(error);
                report.AppendLine();
            }

            string reportPath = Path.Combine(
                outputFolder,
                "ExportReport.txt");

            await File.WriteAllTextAsync(
                reportPath,
                report.ToString(),
                Encoding.UTF8,
                cancellationToken);
        }

        public Task<byte[]> GenerateTableScriptAsync(string schemaName, string tableName, CancellationToken cancellationToken = default)
        {
            return Task.Run(() =>
            {
                cancellationToken.ThrowIfCancellationRequested();
                ServerConnection con = new ServerConnection { ConnectionString = _connectionString };
                try
                {
                    Server server = new Server(con);
                    string dbName = con.DatabaseName;
                    if (string.IsNullOrWhiteSpace(dbName))
                    {
                        throw new InvalidOperationException("Database name is missing in connection string.");
                    }
                    Database db = server.Databases[dbName] ?? throw new InvalidOperationException($"Database '{dbName}' not found.");
                    Microsoft.SqlServer.Management.Smo.Table table = db.Tables[tableName, schemaName] ?? throw new InvalidOperationException($"Table '[{schemaName}].[{tableName}]' not found.");
                    ScriptingOptions options = new ScriptingOptions
                    {
                        ScriptSchema = true,
                        ScriptData = false,
                        ScriptForCreateOrAlter=true,
                        //keys & constraints
                        DriAll = true,
                        DriAllConstraints = true,
                        DriPrimaryKey = true,
                        DriForeignKeys = true,
                        DriUniqueKeys = true,
                        DriChecks = true,
                        DriDefaults = true,

                        //other objects
                        Indexes = true,
                        Triggers = true,
                        ExtendedProperties = true,


                        //script formatting
                        IncludeHeaders = true,
                        SchemaQualify = true,
                        IncludeIfNotExists = false
                    };

                    cancellationToken.ThrowIfCancellationRequested();
                    StringCollection scripts = table.Script(options);
                    StringBuilder scriptBuilder = new StringBuilder();
                    scriptBuilder.AppendLine($"USE [{dbName}]");
                    scriptBuilder.AppendLine("GO");
                    foreach (string script in scripts)
                    {
                        cancellationToken.ThrowIfCancellationRequested();
                        scriptBuilder.AppendLine(script);
                        scriptBuilder.AppendLine("GO");
                        scriptBuilder.AppendLine();
                    }
                    string finalScript = scriptBuilder.ToString();
                    //Removing 'COLLATE <some value>' 
                    finalScript = Regex.Replace(finalScript, @"\s+COLLATE\s+[A-Za-z0-9_]+", "", RegexOptions.IgnoreCase);
                    return Encoding.UTF8.GetBytes(finalScript);
                }
                finally
                {
                    con.Disconnect();
                }

            }, cancellationToken);
        }
        
        //generate table scripts into files & as well as Database
        public async Task<List<GenerateTableScriptsInfo>> GenerateTablesScriptsAsync(string path)
        {
            path = Path.Combine(path, "TableScripts");
            GenerateTableScriptsInfo generateTableScriptsInfo = new GenerateTableScriptsInfo()
            {
                TotalGeneratedFiles = 0,
                TotalScriptsExecuted = 0,
                RootPath=path,
                TableStatuses = new List<TableStatus>()
            };

            List<GenerateTableScriptsInfo> generateTableScriptsInfos = new List<GenerateTableScriptsInfo>();
            SqlConnection con=new SqlConnection(_connectionString);
            List<TableHierarchyDTO> tables=await _tableHierarchy.GetAllTablesAsync();
            foreach (TableHierarchyDTO table in tables)
            {
                TableStatus tableStatus = new TableStatus();
                //Console.WriteLine($"{count++}) {table.TableName}");

                byte[] scriptInBytes = await this.GenerateTableScriptAsync($"{table.SchemaName}", $"{table.TableName}");
                string script = Encoding.UTF8.GetString(scriptInBytes);
                string fileFullpath = Path.Combine(path,$"{table.SchemaName}.{table.TableName}.sql");
                await UtilityService.WriteScriptToFileAsync(script, fileFullpath);
                tableStatus.FileName = $"{table.SchemaName}.{table.TableName}.sql";
                tableStatus.TableName = $"{table.SchemaName}.{table.TableName}";
                generateTableScriptsInfo.TotalGeneratedFiles++;
                try
                {
                    await UtilityService.ExecuteScriptAsync(script, _connectionString);
                    generateTableScriptsInfo.TotalScriptsExecuted++;
                    tableStatus.IsScriptExecuted = true;
                    tableStatus.Message = $"{table.SchemaName}.{table.TableName} table Created in {con.Database}({con.DataSource})";
                }
                catch(Exception ex)
                {
                    tableStatus.IsScriptExecuted= false;
                    tableStatus.Message= ex.Message;
                }
                generateTableScriptsInfo.TableStatuses.Add(tableStatus);
                generateTableScriptsInfos.Add(generateTableScriptsInfo);
            }
            return generateTableScriptsInfos;
        }
        private static bool ContainsSelectedTable(
            SchemaDifference difference,
            string schemaName,
            string tableName)
        {
            if (MatchesTable(
                difference.SourceObject,
                schemaName,
                tableName)
                ||
                MatchesTable(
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

        private static bool MatchesTable(
            Microsoft.SqlServer.Dac.Model.TSqlObject? sqlObject,
            string schemaName,
            string tableName)
        {
            if (sqlObject == null)
                return false;

            var parts = sqlObject.Name.Parts;

            return parts.Count == 2
                && string.Equals(
                    parts[0],
                    schemaName,
                    StringComparison.OrdinalIgnoreCase)
                && string.Equals(
                    parts[1],
                    tableName,
                    StringComparison.OrdinalIgnoreCase)
                && sqlObject.ObjectType.Name.Contains(
                    "Table",
                    StringComparison.OrdinalIgnoreCase);
        }

        public string GetConnectionString()
        {
            return _connectionString;
        }
    }
}
