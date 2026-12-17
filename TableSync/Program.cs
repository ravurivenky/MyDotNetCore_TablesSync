using System.Configuration;
using System.Text;
using TablesSync.Services;
using TableSync.Models;
using TableSync.Models.Data;
using TableSync.Models.DTOs;
using TableSync.Services;
/*
 PROD & DEV:
---------------
Tables in Hierarchy order 
1) PROD & DEV changes script backup
2) Generate table scripts from PROD
3) DEV Tables drop
4) PROD Table script create in DEV
5) Data load
	i) Encryption
	ii) identity
6) DEV Changes script run
 */
namespace TableSync
{
    public class Program
    {
        public static void Main(string[] args)
        {
            var builder = WebApplication.CreateBuilder(args);


            string? devScriptsOutputPath = builder.Configuration["Paths:ScriptsOutputPath:DevPath"];
            string? prodScriptsOutputPath = builder.Configuration["Paths:ScriptsOutputPath:ProdPath"];
            string? devConStr = builder.Configuration.GetConnectionString("DevConnection");
            string? prodConStr = builder.Configuration.GetConnectionString("ProdConnection");

            //register services
            builder.Services.AddSingleton<TableHierarchyService>((provider) =>
            {
                return new TableHierarchyService(builder.Configuration.GetConnectionString("ProdConnection")!);
            }); //create instance only once for entire project
            builder.Services.AddSingleton<SQLObjectsScriptsService>();
            builder.Services.AddSingleton<TableComparisonService>();
            builder.Services.AddSingleton<DatabaseObjectService>();
            builder.Services.AddSingleton<SqlScriptExecutionService>();
            builder.Services.AddSingleton<SqlTableTransferService>();

            var app = builder.Build();

            //get all tables in hierarchy order
            app.MapGet("/", async () =>
            {
                TableHierarchyService tableHierarchyService = app.Services.GetRequiredService<TableHierarchyService>();
                string conStr=tableHierarchyService.GetConnectionString();
                List<TableHierarchyDTO> tablesHierarchy = await tableHierarchyService.GetAllTablesAsync();
                return tablesHierarchy;
            });

            SQLObjectsScriptsService sqlObjectsScriptsServiceDev = app.Services.GetRequiredService<SQLObjectsScriptsService>();
            //get DEV DB objects scripts(Schema,SP,Table(include all constraints,Indexes,Triggers),UserFun,View)
            app.MapGet("/GenerateDevDBObjects", async () =>
            {
                ScriptExportResult scriptsResult = await sqlObjectsScriptsServiceDev.GenerateDatabaseScriptsAsync("ZEP", devScriptsOutputPath!);
                return scriptsResult;
            });

            //get PROD DB objects scripts(Schema,SP,Table(include all constraints,Indexes,Triggers),UserFun,View)
            app.MapGet("/GenerateProdDBObjects", async () =>
            {
                string? conStr = builder.Configuration.GetConnectionString("ProdConnection");
                ScriptExportResult scriptsResult = await sqlObjectsScriptsServiceDev.GenerateDatabaseScriptsAsync("ZEP", prodScriptsOutputPath!, conStr);
                return scriptsResult;
            });

            //take all modified table and its objects scripts
            app.MapGet("/ModifiedTablesScripts", async () =>
            {
                TableComparisonService tableComparisonService = app.Services.GetRequiredService<TableComparisonService>();
                string? path = Path.Combine(devScriptsOutputPath!, "TableChangesScript");
                if (Path.Exists(path))
                {
                    Directory.Delete(path, true);
                }
                List<string> filePaths = await tableComparisonService.CompareTablesAsync(prodConStr!, path);
                return filePaths;
            });


            //take all tables scripts
            app.MapGet("/TablesScripts", async () =>
            {
                List<GenerateTableScriptsInfo> infos=await sqlObjectsScriptsServiceDev.GenerateTablesScriptsAsync(devScriptsOutputPath!);
                return infos;
            });

           
            //drop all tables
            app.MapGet("/DropAllTables", async () =>
            {
                ///Drop All tables:
                //Verify 1st
                DropAllTablesResult res = await UtilityService.DropAllTablesAsync(devConStr!, dryRun: true);
                return res;
                ////Confirm Drop all tables
                //DropAllTablesResult res = await UtilityService.DropAllTablesAsync(devConStr!, dryRun: false, confirmDropAllTables: true);
                //return res;
            });

            //get all object names
            app.MapGet("/GetAllObjects", async () =>
            {
                DatabaseObjectService databaseObjectServiceDev = app.Services.GetRequiredService<DatabaseObjectService>();
                DatabaseInventoryDto res =await databaseObjectServiceDev.GetDatabaseObjectsAsync();
                return res;
            });

            //get SPs, Functions & Views
            app.MapGet("/GetSPFunView", async () =>
            {
                DatabaseObjectService databaseObjectServiceDev = app.Services.GetRequiredService<DatabaseObjectService>();
                var res = await databaseObjectServiceDev.GetSPs_Funcs_Views();
                return res;
            });

            app.MapGet("/GetAllTables", async () =>
            {
                DatabaseObjectService databaseObjectServiceDev = app.Services.GetRequiredService<DatabaseObjectService>();
                var res = await databaseObjectServiceDev.GetAllTables();
                return res;
            });

            //Execute script from a file
            app.MapGet("/ExecuteScript", async () =>
            {
                SqlScriptExecutionService sqlScriptExecutionService = app.Services.GetRequiredService<SqlScriptExecutionService>();
                //SqlExecutionResult res= await sqlScriptExecutionService.ExecuteSqlFileAsync("dbo", "Dependents", "Table");
                //SqlExecutionResult res= await sqlScriptExecutionService.ExecuteSqlFileAsync("dbo", "MergeDependents", "StoredProcedure");
                //Execute All SP's, Functions & Views at a time
                List<SqlExecutionResult> res=await sqlScriptExecutionService.ExecuteAllSPFuncViews();
                return res;
            });

            //load data
            app.MapGet("/LoadData", async () =>
            {
                SqlTableTransferService sqlTableTransferService = app.Services.GetRequiredService<SqlTableTransferService>();
                TableTransferResult res= await sqlTableTransferService.TransferTableAsync("dbo", "EmployeeDetails", EncryptedColumnsData.Columns["EmployeeDetails"]);
                return res;
            });
            app.Run();
        }
    }
}

#region old
//using TablesSync.Services;
//using TableSync.Models;
//using TableSync.Models.Data;
//using TableSync.Models.DTOs;
//using TableSync.Services;

//namespace TableSync
//{
//    public class Program
//    {
//        public static void Main(string[] args)
//        {
//            var builder = WebApplication.CreateBuilder(args);

//            string devConString = builder.Configuration.GetConnectionString("DevConnection")!;
//            string prodConString = builder.Configuration.GetConnectionString("ProdConnection")!;

//            builder.Services.AddScoped<TableHierarchyService>();
//            builder.Services.AddScoped<SQLObjectsScriptsService>();
//            builder.Services.AddScoped<SelectedTableComparisonService>();
//            builder.Services.AddScoped<DatabaseObjectService>();
//            builder.Services.AddScoped<DatabaseScriptService>();
//            builder.Services.AddScoped<SqlTableTransferService>();



//            var app = builder.Build();

//            app.MapGet("/", async () =>
//            {
//                //to get table hierarchy
//                //var service = app.Services.CreateScope().ServiceProvider.GetRequiredService<TableHierarchyService>();
//                //var tables = await service.GetAllTablesAsync();
//                //return tables.OrderBy(t => t.Level);//.Select(t => new { t.TableName, t.Level });

//                //take Table schema and generate that in a single file
//                //var service = app.Services.CreateScope().ServiceProvider.GetRequiredService<SQLObjectsScriptsService>();
//                //string path=await service.WriteTableScriptToFile("dbo", "EmployeeDetails", @"D:\TableSync\");
//                //string path=await service.CompareTableAsync(devConString, prodConString, "dbo", "TileAccess", @"D:\TableSync\"); //not getting proper script

//                //compare tables and take script file for each table if modified 
//                //var service = app.Services.CreateScope().ServiceProvider.GetRequiredService<SelectedTableComparisonService>();
//                ////take all Table schemas and generate files for each table
//                //List<string> result = await service.CompareTablesAsync(
//                //    devConString,
//                //    prodConString,
//                //    @"D:\TablesSync\Scripts");

//                //get all Database objects
//                // var service = app.Services.CreateScope().ServiceProvider.GetRequiredService<DatabaseObjectService>();
//                //var DbObjects= await service.GetDatabaseObjectsAsync("ZEP");
//                // // return DbObjects;
//                // var res=DatabaseObjectService.GroupObjectsByType("ZEP", DbObjects);
//                // return res;

//                //not working
//                //var service = app.Services.CreateScope().ServiceProvider.GetRequiredService<DatabaseScriptService>();
//                //service.GetObjectScript(new DatabaseScriptRequest
//                //{
//                //    DatabaseName="ZEP",
//                //    Category="SCHEMA_OBJECT",
//                //    ObjectType="SQL_STORED_PROCEDURE",
//                //    SchemaName="dbo",
//                //    ObjectName="GetEmployeeDetails",
//                //    UseCreateOrAlter=true
//                //});

//                // //get each DB object script into seperate file
//                // var service = app.Services.CreateScope().ServiceProvider.GetRequiredService<SQLObjectsScriptsService>();
//                //return await service.GenerateDatabaseScriptsAsync("ZEP", @"D:\TablesSync\Scripts");

//                //some of Encrypted columns list
//                //EncryptedColumnsData.Columns["Dependents"].Add("Pay");
//                //return EncryptedColumnsData.Columns;

//                //table load
//                //var service = new SqlTableTransferService(prodConString,devConString);
//                var service = app.Services.CreateScope().ServiceProvider.GetRequiredService<SqlTableTransferService>();
//                var cancellationTokenSource = new CancellationTokenSource();
//                //TableTransferResult result = await service.TransferTableAsync(
//                //    schemaName: "dbo",
//                //    tableName: "EmployeeDetails",
//                //    encryptedColumnNames: EncryptedColumnsData.Columns["EmployeeDetails"],
//                //    batchSize: 10000,
//                //    cancellationToken: cancellationTokenSource.Token);
//                TableTransferResult result = await service.TransferTableAsync(
//                schemaName: "dbo",
//                tableName: "Dependents",
//                encryptedColumnNames: EncryptedColumnsData.Columns["Dependents"],
//                batchSize: 10000,
//                cancellationToken: cancellationTokenSource.Token);

//                return result;

//            });


//            app.Run();
//        }
//    }
//}

#endregion