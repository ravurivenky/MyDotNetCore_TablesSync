using Microsoft.Data.SqlClient;
using System.Globalization;
using System.Text.RegularExpressions;
using TableSync.Models;
using TableSync.Models.DTOs;

namespace TableSync.Services
{
    public class SqlScriptExecutionService
    {
        private readonly IConfiguration? _configuration;
        private readonly ILogger<SqlScriptExecutionService> _logger;
        private readonly DatabaseObjectService _databaseObjectService;
        private readonly string? _connectionString;
        public SqlScriptExecutionService(
            IConfiguration configuration, DatabaseObjectService databaseObjectService,
            ILogger<SqlScriptExecutionService> logger)
        {
            _configuration = configuration;
            _databaseObjectService = databaseObjectService;
            _logger = logger;
            _connectionString = configuration.GetConnectionString("DevConnection") 
                ?? throw new InvalidOperationException("connectionString not found.");
        }
        public SqlScriptExecutionService(string connectionString, DatabaseObjectService databaseObjectService,
            ILogger<SqlScriptExecutionService> logger)
        {
           _connectionString = connectionString;
            _databaseObjectService = databaseObjectService;
            _logger = logger;
        }

        //execute generated sql script files from any environment, by default from DEV
        public async Task<SqlExecutionResult> ExecuteSqlFileAsync(
            string schemaName,string objectName,string objectType,
            CancellationToken cancellationToken = default)
        {
            var result = new SqlExecutionResult
            {
                ObjectName = objectName,
                ObjectType = objectType,
                SchemaName= schemaName,
            };

            try
            {
               
                 // Read configuration
                 string devfolderPath =
                        _configuration?["Paths:ScriptsOutputPath:DevPath"]
                        ?? throw new InvalidOperationException("Script folder path not configured.");


                string devConnectionString = _connectionString??throw new InvalidOperationException("connection string not configured."); ;
                   
                int commandTimeout = int.TryParse(
                    _configuration["AppSettings:SqlCommandTimeout"],
                    out int timeout) && timeout > 0 ? timeout : 300;

                // Get SQL file path
                string filePath = Path.Combine(
                    devfolderPath, objectType,
                    $"{schemaName}.{objectName}.sql");

                string nae = Path.GetFileNameWithoutExtension(filePath);

                // Validate object name
                if (string.IsNullOrWhiteSpace(objectName) ||
                    $"{schemaName}.{objectName}" != Path.GetFileNameWithoutExtension(filePath))
                {
                    throw new ArgumentException("Invalid object name.");
                }

                

                if (!File.Exists(filePath))
                    throw new FileNotFoundException("SQL script file not found.", filePath);

                // Read SQL file
                string script = await File.ReadAllTextAsync(
                    filePath,
                    cancellationToken);

                if (string.IsNullOrWhiteSpace(script))
                    throw new InvalidOperationException("SQL script file is empty.");

                // Split GO batches
                IEnumerable<string>? batches = Regex.Split(
                    script,
                    @"^\s*GO\s*(?:--.*)?$",
                    RegexOptions.Multiline | RegexOptions.IgnoreCase).ToList().Where((e)=>e!="");
                
                await using var connection = new SqlConnection(devConnectionString);

                await connection.OpenAsync(cancellationToken);

                // Capture SQL PRINT messages if needed
                connection.InfoMessage += (sender, args) =>
                {
                    foreach (SqlError error in args.Errors)
                    {
                        _logger.LogInformation(
                            "SQL Message: {Message}",
                            error.Message);
                    }
                };

                // Execute batches
                foreach (var batch in batches)
                {
                    if (string.IsNullOrWhiteSpace(batch))
                        continue;

                    cancellationToken.ThrowIfCancellationRequested();

                    await using var command = new SqlCommand(batch, connection)
                    {
                        CommandTimeout = commandTimeout
                    };

                    await command.ExecuteNonQueryAsync(cancellationToken);
                }

                result.IsSuccess = true;
                result.Message = "SQL script executed successfully.";

                _logger.LogInformation(
                    "SQL script executed successfully for {ObjectName}",
                    objectName);
            }
            catch (Exception ex)
            {
                result.IsSuccess = false;
                result.Message = ex.Message;

                _logger.LogError(
                    ex,
                    "SQL script execution failed for {ObjectName}",
                    objectName);
            }

            return result;
        }

        //this for run all SP's, Funcs & Views scripts from DEV, default connection is dev
        public async Task<List<SqlExecutionResult>> ExecuteAllSPFuncViews()
        {
            List<SqlExecutionResult> sqlExecutionResults = new List<SqlExecutionResult>();
            IEnumerable<DatabaseObject> objects =await _databaseObjectService.GetSPs_Funcs_Views();
            foreach (var obj in objects)
            {
                SqlExecutionResult res=await ExecuteSqlFileAsync(obj.SchemaName, obj.ObjectName, obj.ObjectType);
                sqlExecutionResults.Add(res);
            }
            return sqlExecutionResults;
        }
        //this for run all Tables scripts from DEV, default connection is dev
        public async Task<List<SqlExecutionResult>> ExecuteAllTables()
        {
            List<SqlExecutionResult> sqlExecutionResults = new List<SqlExecutionResult>();
            IEnumerable<DatabaseObject> objects =await _databaseObjectService.GetAllTables();
            foreach (var obj in objects)
            {
                SqlExecutionResult res=await ExecuteSqlFileAsync(obj.SchemaName, obj.ObjectName, obj.ObjectType);
                sqlExecutionResults.Add(res);
            }
            return sqlExecutionResults;
        }

        public string GetConnectionString()
        {
            return _connectionString;
        }
    }
}
