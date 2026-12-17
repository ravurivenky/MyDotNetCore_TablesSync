using Microsoft.Data.SqlClient;
using Microsoft.SqlServer.Management.XEvent;
using System.Collections.Generic;
using System.Data;
using System.Linq.Expressions;
using System.Security.Cryptography.Xml;
using TableSync.Models;

namespace TableSync.Services
{
    public class SqlTableTransferService
    {
        private readonly string _prodConnectionString;
        private readonly string _devConnectionString;

        public SqlTableTransferService(
            string prodConnectionString,
            string devConnectionString)
        {
            _prodConnectionString = prodConnectionString;
            _devConnectionString = devConnectionString;
        }
        public SqlTableTransferService(
           IConfiguration configuration)
        {
            _prodConnectionString = configuration.GetConnectionString("ProdConnection")
                ?? throw new InvalidOperationException("ProdConnection not found."); 
            _devConnectionString = configuration.GetConnectionString("DevConnection")
                ?? throw new InvalidOperationException("DevConnection not found."); 
        }

        public async Task<TableTransferResult> TransferTableAsync(
            string schemaName,
            string tableName,
            List<string> encryptedColumnNames,
            int batchSize = 10000,
            CancellationToken cancellationToken = default)
        {
            var result = new TableTransferResult
            {
                TableName = tableName,
                Status = "Started"
            };

            SqlConnection? prodConnection = null;
            SqlConnection? devConnection = null;

            try
            {
                if (batchSize <= 0)
                    throw new ArgumentOutOfRangeException(nameof(batchSize));

                encryptedColumnNames ??= new List<string>();

                var encryptedColumns = new HashSet<string>(
                    encryptedColumnNames,
                    StringComparer.OrdinalIgnoreCase);

                prodConnection = new SqlConnection(_prodConnectionString);
                devConnection = new SqlConnection(_devConnectionString);

                await prodConnection.OpenAsync(cancellationToken);
                await devConnection.OpenAsync(cancellationToken);

                // -------------------------------------------------
                // 1. Validate both tables.
                // -------------------------------------------------
                await UtilityService.ValidateTableAsync(
                    prodConnection, schemaName, tableName, cancellationToken);

                await UtilityService.ValidateTableAsync(
                    devConnection, schemaName, tableName, cancellationToken);

                // -------------------------------------------------
                // 2. Discover PROD encryption key and certificate.
                // -------------------------------------------------
                EncryptionKeyInfo prodEncryption =
                    await UtilityService.DiscoverEncryptionKeyAsync(
                        prodConnection,
                        cancellationToken);

                // -------------------------------------------------
                // 3. Discover DEV encryption key and certificate.
                // -------------------------------------------------
                EncryptionKeyInfo devEncryption =
                    await UtilityService.DiscoverEncryptionKeyAsync(
                        devConnection,
                        cancellationToken);

                // -------------------------------------------------
                // 4. Get source and destination columns.
                // -------------------------------------------------
                var prodColumns = await UtilityService.GetColumnsAsync(
                    prodConnection,
                    schemaName,
                    tableName,
                    cancellationToken);

                var devColumns = await UtilityService.GetColumnsAsync(
                    devConnection,
                    schemaName,
                    tableName,
                    cancellationToken);

                // Transfer only columns that exist in BOTH PROD and DEV.
                // PROD-only and DEV-only columns are intentionally ignored.
                var devColumnSet = new HashSet<string>(
                    devColumns,
                    StringComparer.Ordinal);

                var columns = prodColumns
                    .Where(column => devColumnSet.Contains(column))
                    .ToList();

                if (columns.Count == 0)
                {
                    throw new InvalidOperationException(
                        $"No matching insertable columns found between " +
                        $"PROD and DEV table {schemaName}.{tableName}.");
                }

                // Only treat configured encrypted columns as encrypted when
                // the column is part of the common PROD/DEV column set.
                // Configured columns missing from either table are ignored.
                encryptedColumns.IntersectWith(columns);

                // -------------------------------------------------
                // 5. Validate encrypted column configuration.
                // -------------------------------------------------
                if (encryptedColumns.Count > 0)
                {
                    // Validate that configured columns are binary.
                    await UtilityService.ValidateBinaryColumnsAsync(
                        prodConnection,
                        schemaName,
                        tableName,
                        encryptedColumns,
                        cancellationToken);

                    await UtilityService.ValidateBinaryColumnsAsync(
                        devConnection,
                        schemaName,
                        tableName,
                        encryptedColumns,
                        cancellationToken);
                }

                // -------------------------------------------------
                // 6. Get exact source count.
                // -------------------------------------------------
                result.TotalCount = await UtilityService.GetTableRecordCountAsync(
                    prodConnection.ConnectionString,
                    schemaName,
                    tableName,
                    cancellationToken);

                // -------------------------------------------------
                // 7. Open PROD symmetric key.
                // -------------------------------------------------
                //if (encryptedColumns.Count > 0)
                //{
                //    await OpenSymmetricKeyAsync(
                //        prodConnection,
                //        prodEncryption,
                //        cancellationToken);

                //    await ValidateOpenKeyAsync(
                //        prodConnection,
                //        prodEncryption,
                //        cancellationToken);
                //}


                // -------------------------------------------------
                // 8. Open DEV symmetric key.
                // -------------------------------------------------
                //if (encryptedColumns.Count > 0)
                //{
                //    await OpenSymmetricKeyAsync(
                //        devConnection,
                //        devEncryption,
                //        cancellationToken);

                //    await ValidateOpenKeyAsync(
                //        devConnection,
                //        devEncryption,
                //        cancellationToken);
                //}

                // -------------------------------------------------
                // 9. Create temporary staging table in DEV.
                // -------------------------------------------------
                const string stagingTable = "#TransferStage";

                string createStageQuery =UtilityService.BuildStagingQuery(
                    schemaName,
                    tableName,
                    columns,
                    devEncryption,encryptedColumns);

                await UtilityService.ExecuteNonQueryAsync(
                    devConnection,
                    createStageQuery,
                    cancellationToken);

                // -------------------------------------------------
                // Validate encrypted data in PROD has value or not.
                // -------------------------------------------------
                await UtilityService.ValidateDecryptionAsync(
                                 prodConnection,
                                 schemaName,
                                 tableName,
                                 encryptedColumns,
                                 prodEncryption,
                                 cancellationToken);

                // -------------------------------------------------
                // 10. Build PROD SELECT with decryption.
                // -------------------------------------------------
                string sourceQuery =UtilityService.BuildSourceQuery(
                    schemaName,
                    tableName,
                    columns,
                    prodEncryption,encryptedColumns);

               

                // -------------------------------------------------
                // 11. Read PROD and stream into DEV staging.
                // -------------------------------------------------
                using (var sourceCommand = new SqlCommand(
                    sourceQuery,
                    prodConnection))
                {
                    sourceCommand.CommandTimeout = 0;

                    using (var reader =
                        await sourceCommand.ExecuteReaderAsync(
                            CommandBehavior.SequentialAccess,
                            cancellationToken))
                    {
                        using (var bulkCopy = new SqlBulkCopy(
                            devConnection,
                            SqlBulkCopyOptions.KeepIdentity |
                            SqlBulkCopyOptions.TableLock,
                            null))
                        {
                            bulkCopy.DestinationTableName = stagingTable;
                            bulkCopy.BatchSize = batchSize;
                            bulkCopy.NotifyAfter = batchSize;
                            bulkCopy.EnableStreaming = true;
                            bulkCopy.BulkCopyTimeout = 0;

                            foreach (string column in columns)
                            {
                                bulkCopy.ColumnMappings.Add(
                                    column,
                                    column);
                            }
                            long rowsCopied = 0;
                            // Count completed SqlBulkCopy batch notifications.
                            bulkCopy.SqlRowsCopied += (sender, e) =>
                            {
                                rowsCopied = e.RowsCopied;
                                result.BatchCount++;
                            };

                            await bulkCopy.WriteToServerAsync(
                                reader,
                                cancellationToken);
                            
                            // Count the final partial batch, if present.
                            if (rowsCopied % batchSize != 0)
                            {
                                result.BatchCount++;
                            }
                            result.ProcessedCount = rowsCopied;
                        }
                    }
                }

                // -------------------------------------------------
                // 12. Replace DEV records using staged PROD data.
                // -------------------------------------------------
                // Enable IDENTITY_INSERT only when the destination identity
                // column is included in the common column mapping.
                bool hasIdentity = await UtilityService.HasIdentityColumnAsync(
                    devConnection,
                    schemaName,
                    tableName,
                    columns,
                    cancellationToken);

                string destinationQuery =UtilityService.BuildDestinationQuery(
                    schemaName,
                    tableName,
                    columns, 
                    devEncryption,
                    encryptedColumns,
                    hasIdentity);

                await UtilityService.ExecuteNonQueryAsync(
                    devConnection,
                    destinationQuery,
                    cancellationToken);

                // -------------------------------------------------
                // Validate encrypted data in DEV has value or not.
                // -------------------------------------------------
                await UtilityService.ValidateDecryptionAsync(
                                 devConnection,
                                 schemaName,
                                 tableName,
                                 encryptedColumns,
                                 devEncryption,
                                 cancellationToken);

                // -------------------------------------------------
                // 13. Verify destination row count.
                // -------------------------------------------------
                long destinationCount = await UtilityService.GetTableRecordCountAsync(
                    devConnection.ConnectionString,
                    schemaName,
                    tableName,
                    cancellationToken);

                if (destinationCount != result.TotalCount)
                {
                    throw new InvalidOperationException(
                        $"Row count mismatch. PROD: {result.TotalCount}, " +
                        $"DEV: {destinationCount}");
                }


                result.ProcessedCount = destinationCount;
                result.FailedCount = 0;
                result.Status = "Success";

            }
            catch (OperationCanceledException)
            {
                result.Status = "Cancelled";
                result.ProcessedCount = 0;
                result.FailedCount = result.TotalCount;
                result.ErrorMessage = "Transfer cancelled.";
            }
            catch (Exception ex)
            {
                result.Status = "Failed";
                result.ProcessedCount = 0;
                result.FailedCount = result.TotalCount;
                result.ErrorMessage = ex.Message;
            }
            finally
            {
                // Closing connections also closes any session-opened symmetric keys.
                if (prodConnection != null)
                    await prodConnection.DisposeAsync();

                if (devConnection != null)
                    await devConnection.DisposeAsync();
            }

            return result;
        }

        public Dictionary<string,string> GetConnectionStrings()
        {
            Dictionary<string,string> keyValuePairs = new Dictionary<string,string>();
            keyValuePairs.Add("DEV", _devConnectionString);
            keyValuePairs.Add("PROD", _prodConnectionString);
            return keyValuePairs;
        }
    }
}
