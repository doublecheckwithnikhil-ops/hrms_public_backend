using Microsoft.EntityFrameworkCore;
using ClosedXML.Excel;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using HRMSAPI.Data;

public class PaidByBankService : IPaidByBankService
{
    private readonly HRMSContext _context;
    private readonly ILogger<PaidByBankService> _logger;

    public PaidByBankService(HRMSContext context, ILogger<PaidByBankService> logger)
    {
        _context = context ?? throw new ArgumentNullException(nameof(context));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
    }

    // GetPaidByBankRecordsAsync remains unchanged
    public async Task<(List<PaidByBankDTO> Records, int TotalRecords)> GetPaidByBankRecordsAsync(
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
            var query = _context.tblPaidByBanks
                .AsNoTracking()
                .Select(pbb => new PaidByBankDTO
                {
                    tblPaidByBankId = pbb.tblPaidByBankId,
                    Ecode = pbb.Ecode,
                    AC = pbb.A_C,
                    PaidByBank = pbb.PaidByBank,
                    CreatedBy = pbb.CreatedBy,
                    CreatedOn = pbb.CreatedOn,
                    LastUpdatedBy = pbb.LastUpdatedBy,
                    LastUpdatedOn = pbb.LastUpdatedOn,
                    Date = pbb.Date
                });

            // Apply search across all columns
            if (!string.IsNullOrWhiteSpace(searchTerm))
            {
                searchTerm = searchTerm.Trim().ToLower();
                query = query.Where(pbb =>
                    (pbb.Ecode != null && pbb.Ecode.ToLower().Contains(searchTerm)) ||
                    (pbb.AC != null && pbb.AC.ToLower().Contains(searchTerm)) ||
                    (pbb.PaidByBank != null && pbb.PaidByBank.ToString().Contains(searchTerm)) ||
                    (pbb.CreatedBy != null && pbb.CreatedBy.ToLower().Contains(searchTerm)) ||
                    (pbb.CreatedOn != null && pbb.CreatedOn.ToString().Contains(searchTerm)) ||
                    (pbb.LastUpdatedBy != null && pbb.LastUpdatedBy.ToLower().Contains(searchTerm)) ||
                    (pbb.LastUpdatedOn != null && pbb.LastUpdatedOn.ToString().Contains(searchTerm)) ||
                    (pbb.Date != null && pbb.Date.ToString().Contains(searchTerm)) ||
                    pbb.tblPaidByBankId.ToString().Contains(searchTerm));
            }

            // Apply specific ecode filter
            if (!string.IsNullOrWhiteSpace(ecode))
            {
                query = query.Where(pbb => pbb.Ecode != null && pbb.Ecode.Contains(ecode, StringComparison.OrdinalIgnoreCase));
            }

            var totalRecords = await query.CountAsync();
            var records = await query
                .OrderByDescending(pbb => pbb.tblPaidByBankId)
                .Skip((page - 1) * pageSize)
                .Take(pageSize)
                .ToListAsync();

            return (records, totalRecords);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error retrieving paid by bank records for searchTerm: {SearchTerm}, ecode: {Ecode}, page: {Page}, pageSize: {PageSize}", searchTerm, ecode, page, pageSize);
            throw;
        }
    }

    public async Task<(bool Success, string Message)> UploadPaidByBankDataAsync(IFormFile file, string createdBy)
    {
        if (file == null || file.Length == 0)
        {
            _logger.LogWarning("No file uploaded for PaidByBank data upload.");
            return (false, "No file uploaded.");
        }

        if (!file.FileName.EndsWith(".xlsx", StringComparison.OrdinalIgnoreCase))
        {
            _logger.LogWarning("Invalid file format uploaded: {FileName}", file.FileName);
            return (false, "Only .xlsx files are supported.");
        }

        try
        {
            using var transaction = await _context.Database.BeginTransactionAsync();
            var (recordsToAdd, recordsToUpdate, validationErrors) = await ProcessExcelFile(file, createdBy);

            if (validationErrors.Any())
            {
                _logger.LogWarning("Validation errors in file {FileName}: {Errors}", file.FileName, string.Join("; ", validationErrors));
                await transaction.RollbackAsync();
                return (false, $"Invalid data in file: {string.Join("; ", validationErrors)}");
            }

            if (recordsToAdd.Any())
            {
                _context.tblPaidByBanks.AddRange(recordsToAdd);
            }

            if (recordsToUpdate.Any())
            {
                _context.tblPaidByBanks.UpdateRange(recordsToUpdate);
            }

            await _context.SaveChangesAsync();
            await transaction.CommitAsync();
            return (true, "Paid by bank data uploaded successfully.");
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error processing paid by bank data for file: {FileName}", file.FileName);
            return (false, $"Error uploading paid by bank data: {ex.Message}");
        }
    }

    private async Task<(List<tblPaidByBank> RecordsToAdd, List<tblPaidByBank> RecordsToUpdate, List<string> ValidationErrors)>
        ProcessExcelFile(IFormFile file, string createdBy)
    {
        var recordsToAdd = new List<tblPaidByBank>();
        var recordsToUpdate = new List<tblPaidByBank>();
        var validationErrors = new List<string>();
        var seenKeys = new HashSet<(string, DateTime?)>(); // Track duplicates in Excel file

        using var stream = file.OpenReadStream();
        using var workbook = new XLWorkbook(stream);
        var worksheet = workbook.Worksheet(1);
        var rows = worksheet.RowsUsed().Skip(1); // Skip header
        int rowNumber = 2;

        // Load existing records into a list
        var existingRecords = await _context.tblPaidByBanks
            .AsNoTracking()
            .ToListAsync();

        foreach (var row in rows)
        {
            var (record, error) = ParseRow(row, rowNumber, createdBy);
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

            //// Check for duplicates in Excel file
            //if (!seenKeys.Add((record.Ecode, record.Date)))
            //{
            //    validationErrors.Add($"Row {rowNumber}: Duplicate Ecode '{record.Ecode}' and Date '{record.Date}' in file.");
            //    rowNumber++;
            //    continue;
            //}

            // Check for existing record by Ecode and Date
            var existingRecord = existingRecords.FirstOrDefault(r =>
                r.Ecode.Equals(record.Ecode, StringComparison.OrdinalIgnoreCase) &&
                r.Date == record.Date);

            if (existingRecord != null)
            {
                UpdateExistingRecord(existingRecord, record, createdBy);
                recordsToUpdate.Add(existingRecord);
            }
            else
            {
                recordsToAdd.Add(record);
            }
            rowNumber++;
        }

        return (recordsToAdd, recordsToUpdate, validationErrors);
    }

    private static (tblPaidByBank? Record, string? Error) ParseRow(IXLRow row, int rowNumber, string createdBy)
    {
        try
        {
            var ecode = GetCellValue(row.Cell(1));
            var ac = GetCellValue(row.Cell(2));
            var paidByBank = GetCellValue(row.Cell(3));
            var dateValue = GetCellValue(row.Cell(4));

            if (ecode == "NA")
                return (null, $"Row {rowNumber}: Ecode is required.");
            if (string.IsNullOrWhiteSpace(dateValue) || dateValue == "NA")
                return (null, $"Row {rowNumber}: Date is required.");

            var date = ParseDate(dateValue);
            if (!date.HasValue)
                return (null, $"Row {rowNumber}: Invalid Date format.");

            return (new tblPaidByBank
            {
                Ecode = ecode,
                A_C = ac,
                PaidByBank = paidByBank,
                CreatedBy = createdBy,
                CreatedOn = DateTime.UtcNow,
                LastUpdatedBy = createdBy,
                LastUpdatedOn = DateTime.UtcNow,
                Date = date.Value
            }, null);
        }
        catch (Exception ex)
        {
            return (null, $"Row {rowNumber}: Error parsing row - {ex.Message}");
        }
    }

    private static string GetCellValue(IXLCell cell) =>
        string.IsNullOrWhiteSpace(cell.GetValue<string>()) ? "NA" : cell.GetValue<string>().Trim();

    private static DateTime? ParseDate(string? value) =>
        string.IsNullOrWhiteSpace(value) || value == "NA" ? null : DateTime.TryParse(value, out var result) ? result : null;

    private static void UpdateExistingRecord(tblPaidByBank existing, tblPaidByBank newRecord, string createdBy)
    {
        existing.A_C = newRecord.A_C;
        existing.PaidByBank = newRecord.PaidByBank;
        existing.CreatedBy = createdBy;
        existing.CreatedOn = DateTime.UtcNow;
        existing.LastUpdatedBy = createdBy;
        existing.LastUpdatedOn = DateTime.UtcNow;
        existing.Date = newRecord.Date;
    }
}
