using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using ClosedXML.Excel;
using System;
using System.Collections.Generic;
using System.Data;
using System.Linq;
using System.Threading.Tasks;
using HRMSAPI.Data;
using HRMSAPI.Interfaces;

public class ShiftMapService : IShiftMapService
{
    private readonly HRMSContext _context;
    private readonly ILogger<ShiftMapService> _logger;

    public ShiftMapService(HRMSContext context, ILogger<ShiftMapService> logger)
    {
        _context = context ?? throw new ArgumentNullException(nameof(context));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
    }

    public async Task<(List<ShiftMapDTO> Records, int TotalRecords)> GetShiftMapRecordsAsync(
        string? searchTerm = null,
        string? ecode = null,
        int page = 1,
        int pageSize = 10)
    {
        if (page < 1 || pageSize < 1)
        {
            _logger.LogWarning("Invalid pagination parameters: page={Page}, pageSize={PageSize}", page, pageSize);
            throw new ArgumentException("Page and pageSize must be greater than 0.");
        }

        try
        {
            var records = new List<ShiftMapDTO>();
            int totalRecords = 0;

            using var connection = _context.Database.GetDbConnection();
            await connection.OpenAsync();

            using var command = connection.CreateCommand();
            command.CommandText = "sp_GetShiftMapRecords";
            command.CommandType = CommandType.StoredProcedure;

            // Add parameters
            command.Parameters.Add(new SqlParameter("@SearchTerm", (object)searchTerm ?? DBNull.Value));
            command.Parameters.Add(new SqlParameter("@Ecode", (object)ecode ?? DBNull.Value));
            command.Parameters.Add(new SqlParameter("@Page", page));
            command.Parameters.Add(new SqlParameter("@PageSize", pageSize));

            using var reader = await command.ExecuteReaderAsync();

            // First result set: TotalRecords
            if (await reader.ReadAsync())
            {
                totalRecords = reader.GetInt32("TotalRecords");
            }

            // Move to the next result set: Records
            if (await reader.NextResultAsync())
            {
                while (await reader.ReadAsync())
                {
                    records.Add(new ShiftMapDTO
                    {
                        ShiftMapID = reader.GetInt32("ShiftMapID"),
                        Ecode = reader.GetString("Ecode"),
                        ShiftID = reader.GetInt32("ShiftID"),
                        ShiftName = reader.GetString("ShiftName"),
                        CreatedBy = reader.GetString("CreatedBy"),
                        CreatedOn = reader.GetDateTime("CreatedOn"),
                        LastUpdatedBy = reader.IsDBNull("LastUpdatedBy") ? null : reader.GetString("LastUpdatedBy"),
                        LastUpdatedOn = reader.IsDBNull("LastUpdatedOn") ? null : reader.GetDateTime("LastUpdatedOn")
                    });
                }
            }

            await connection.CloseAsync();
            return (records, totalRecords);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error retrieving shift map records for searchTerm: {SearchTerm}, ecode: {Ecode}, page: {Page}, pageSize: {PageSize}", searchTerm, ecode, page, pageSize);
            throw;
        }
    }

    public async Task<(bool Success, string Message)> UploadShiftMapDataAsync(IFormFile file, string createdBy = "System")
    {
        if (file == null || file.Length == 0)
        {
            _logger.LogWarning("No file uploaded for ShiftMap data upload.");
            return (false, "No file uploaded.");
        }

        if (!file.FileName.EndsWith(".xlsx", StringComparison.OrdinalIgnoreCase))
        {
            _logger.LogWarning("Invalid file format uploaded: {FileName}", file.FileName);
            return (false, "Only .xlsx files are supported.");
        }

        using var transaction = await _context.Database.BeginTransactionAsync();
        try
        {
            var (records, validationErrors) = await ProcessExcelFile(file, createdBy);

            if (validationErrors.Any())
            {
                _logger.LogWarning("Validation errors in file {FileName}: {Errors}", file.FileName, string.Join("; ", validationErrors));
                await transaction.RollbackAsync();
                return (false, $"Invalid data in file: {string.Join("; ", validationErrors)}");
            }

            foreach (var record in records)
            {
                var cmdText = "EXEC sp_UpsertShiftMap @Ecode, @ShiftName, @CreatedBy, @CreatedOn, @LastUpdatedBy, @LastUpdatedOn";
                var parameters = new[]
                {
                new SqlParameter("@Ecode", record.Ecode),
                new SqlParameter("@ShiftName", record.ShiftName),
                new SqlParameter("@CreatedBy", createdBy),
                new SqlParameter("@CreatedOn", DateTime.UtcNow),
                new SqlParameter("@LastUpdatedBy", createdBy),
                new SqlParameter("@LastUpdatedOn", DateTime.UtcNow),
            };

                try
                {
                    await _context.Database.ExecuteSqlRawAsync(cmdText, parameters);
                }
                catch (SqlException ex) when (ex.Number == 50000)
                {
                    _logger.LogWarning("Invalid ShiftName '{ShiftName}' for Ecode '{Ecode}'", record.ShiftName, record.Ecode);
                    await transaction.RollbackAsync();
                    return (false, $"Invalid ShiftName '{record.ShiftName}' for Ecode '{record.Ecode}'.");
                }
            }

            await transaction.CommitAsync();
            return (true, "Shift map data uploaded successfully.");
        }
        catch (Exception ex)
        {
            await transaction.RollbackAsync();
            _logger.LogError(ex, "Error processing shift map data for file: {FileName}", file.FileName);
            return (false, $"Error uploading shift map data: {ex.Message}");
        }
    }

    // Assumes: using ClosedXML.Excel; using Microsoft.EntityFrameworkCore; using Microsoft.Data.SqlClient;

    private async Task<(List<ShiftMapRecord> Records, List<string> ValidationErrors)> ProcessExcelFile(IFormFile file, string createdBy)
    {
        var records = new List<ShiftMapRecord>();
        var validationErrors = new List<string>();
        var seenKeys = new HashSet<(string, string)>(); // Track duplicates in Excel file (Ecode, ShiftName)
        var allowedShiftNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
    {
        "General Shift",
        "Morning Shift",
        "Morning 2 Shift",
        "Afternoon Shift",
        "Evening Shift",
        "Night Shift",
        "Night Shift 2"
    };

        try
        {
            using var stream = file.OpenReadStream();
            using var workbook = new XLWorkbook(stream);
            var worksheet = workbook.Worksheet(1);
            var rows = worksheet.RowsUsed().Skip(1); // Skip header
            int rowNumber = 2;

            // Load valid Ecodes from database
            var validEcodes = await _context.tblEmployees
                .AsNoTracking()
                .Select(e => e.Ecode)
                .ToListAsync();

            foreach (var row in rows)
            {
                var (record, error) = ParseRow(row, rowNumber, createdBy, allowedShiftNames);
                if (error != null)
                {
                    validationErrors.Add(error);
                    rowNumber++;
                    continue;
                }

                if (record.Ecode == "NA")
                {
                    validationErrors.Add($"Row {rowNumber}: Ecode is required.");
                    rowNumber++;
                    continue;
                }

                if (!validEcodes.Contains(record.Ecode, StringComparer.OrdinalIgnoreCase))
                {
                    validationErrors.Add($"Row {rowNumber}: Invalid Ecode '{record.Ecode}'.");
                    rowNumber++;
                    continue;
                }

                // Check for duplicates in Excel file
                if (!seenKeys.Add((record.Ecode, record.ShiftName)))
                {
                    validationErrors.Add($"Row {rowNumber}: Duplicate Ecode '{record.Ecode}' and ShiftName '{record.ShiftName}' in file.");
                    rowNumber++;
                    continue;
                }

                records.Add(record);
                rowNumber++;
            }

            return (records, validationErrors);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error processing Excel file: {FileName}", file.FileName);
            validationErrors.Add($"Error processing Excel file: {ex.Message}");
            return (records, validationErrors);
        }
    }

    private static (ShiftMapRecord? Record, string? Error) ParseRow(IXLRow row, int rowNumber, string createdBy, HashSet<string> allowedShiftNames)
    {
        try
        {
            var ecode = GetCellValue(row.Cell(1));
            var shiftName = GetCellValue(row.Cell(2));

            if (ecode == "NA")
                return (null, $"Row {rowNumber}: Ecode is required.");
            if (string.IsNullOrWhiteSpace(shiftName) || shiftName == "NA")
                return (null, $"Row {rowNumber}: ShiftName is required.");

            if (!allowedShiftNames.Contains(shiftName))
                return (null, $"Row {rowNumber}: Invalid ShiftName '{shiftName}'. Must be one of: {string.Join(", ", allowedShiftNames)}.");

            return (new ShiftMapRecord
            {
                Ecode = ecode,
                ShiftName = shiftName
            }, null);
        }
        catch (Exception ex)
        {
            return (null, $"Row {rowNumber}: Error parsing row - {ex.Message}");
        }
    }

    private static string GetCellValue(IXLCell cell) =>
        string.IsNullOrWhiteSpace(cell.GetValue<string>()) ? "NA" : cell.GetValue<string>().Trim();
}
    public class ShiftMapRecord
    {
        public string Ecode { get; set; }
        public string ShiftName { get; set; }
    }


