using ClosedXML.Excel;
using HRMSAPI.Data;
using HRMSAPI.Interfaces;
using Roomsy.DTOS.GenericsResponses;
using System.Net;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Microsoft.AspNetCore.Http;
using System.Collections.Generic;
using System.Threading.Tasks;
using System.Linq;
using System;
using System.IO;

namespace HRMSAPI.Implementation
{
    public class UploaderService : BaseService, IUploaderService
    {
        private readonly HRMSContext _context;
        private readonly ILogger<UploaderService> _logger;

        public UploaderService(HRMSContext context, ILogger<UploaderService> logger) : base(context)
        {
            _context = context;
            _logger = logger;
        }
        private bool ParseYesNo(string value)
        {
            return !string.IsNullOrEmpty(value) && value.Trim().ToLower() == "yes";
        }

        public async Task<FetchAndResponse> UploadEmpAttendanceMasterAsync(IFormFile file)
        {
            var expectedHeaders = new[] { "E.CODE", "MONTH", "MACHINE", "MANUAL", "TOTAL PRESENT", "PRESENT ON WEEKLYOFF" };
            if (file == null || file.Length == 0)
                return BuildFetchErrorResponse("No file uploaded", HttpStatusCode.BadRequest);

            using var stream = file.OpenReadStream();
            using var workbook = new XLWorkbook(stream);
            var worksheet = workbook.Worksheet(1);

            // Validate headers
            for (int i = 0; i < expectedHeaders.Length; i++)
            {
                var cellValue = worksheet.Cell(1, i + 1).GetValue<string>().Trim();
                if (!string.Equals(cellValue, expectedHeaders[i], System.StringComparison.OrdinalIgnoreCase))
                    return BuildFetchErrorResponse($"Header mismatch at column {i + 1}: Expected '{expectedHeaders[i]}', found '{cellValue}'", HttpStatusCode.BadRequest);
            }
            if (worksheet.Row(1).CellsUsed().Count() != expectedHeaders.Length)
                return BuildFetchErrorResponse("Header count mismatch", HttpStatusCode.BadRequest);

            var rows = worksheet.RowsUsed().Skip(1).ToList();

            // Helper to format month as MMM-yy
            string FormatMonth(string input)
            {
                if (string.IsNullOrWhiteSpace(input)) return string.Empty;
                input = input.Trim();
                DateTime dt;
                // Try parse as date
                if (DateTime.TryParse(input, out dt))
                {
                    return dt.ToString("MMM-yy").ToUpper();
                }
                // Try parse as MMM-yy or similar
                if (DateTime.TryParseExact(input, new[] { "MMM-yy", "MMM-yyyy", "MM-yyyy", "MM-yy", "yyyy-MM", "yy-MM" }, null, System.Globalization.DateTimeStyles.None, out dt))
                {
                    return dt.ToString("MMM-yy").ToUpper();
                }
                // If already in format, just uppercase
                if (input.Length == 6 && input[3] == '-')
                    return input.ToUpper();
                return input.ToUpper();
            }

            // Check for duplicate (E_CODE, MONTH) in Excel
            var seenKeys = new HashSet<string>(System.StringComparer.OrdinalIgnoreCase);
            foreach (var row in rows)
            {
                var ecode = row.Cell(1).GetValue<string>()?.Trim();
                var monthRaw = row.Cell(2).GetValue<string>()?.Trim();
                var month = FormatMonth(monthRaw);
                var key = $"{ecode}|{month}";
                if (!seenKeys.Add(key))
                    return BuildFetchErrorResponse($"Duplicate combination of E_CODE '{ecode}' and MONTH '{month}' found in Excel.", HttpStatusCode.BadRequest);
            }

            // Upsert logic using (E_CODE, MONTH) as key
            var keys = rows.Select(r => new {
                E_CODE = r.Cell(1).GetValue<string>()?.Trim(),
                MONTH = FormatMonth(r.Cell(2).GetValue<string>()?.Trim())
            }).ToList();

            var ecodes = keys.Select(k => k.E_CODE).Distinct().ToList();
            var months = keys.Select(k => k.MONTH).Distinct().ToList();

            // Fetch all possible matches from DB
            var existing = await _context.EmpAttendanceMasters.AsQueryable()
                .Where(x => ecodes.Contains(x.E_CODE) && months.Contains(x.MONTH))
                .ToListAsync();

            // Build dictionary with composite key
            var existingDict = existing.ToDictionary(x => $"{x.E_CODE}|{x.MONTH}", System.StringComparer.OrdinalIgnoreCase);

            var newRows = new List<EmpAttendanceMaster>();
            var updatedRows = new List<EmpAttendanceMaster>();

            foreach (var row in rows)
            {
                var ecode = row.Cell(1).GetValue<string>()?.Trim();
                var monthRaw = row.Cell(2).GetValue<string>()?.Trim();
                var month = FormatMonth(monthRaw);
                if (string.IsNullOrEmpty(ecode) || string.IsNullOrEmpty(month)) continue;
                var key = $"{ecode}|{month}";

                if (existingDict.TryGetValue(key, out var existingRow))
                {
                    // Update
                    existingRow.MACHINE = row.Cell(3).GetValue<string>()?.Trim();
                    existingRow.MANUAL = row.Cell(4).GetValue<string>()?.Trim();
                    existingRow.TOTAL_PRESENT = row.Cell(5).GetValue<decimal>();
                    existingRow.PRESENT_ON_WEEKLYOFF = row.Cell(6).GetValue<decimal>();
                    existingRow.MONTH = month; // Ensure format
                    updatedRows.Add(existingRow);
                }
                else
                {
                    // Insert
                    newRows.Add(new EmpAttendanceMaster
                    {
                        E_CODE = ecode,
                        MONTH = month,
                        MACHINE = row.Cell(3).GetValue<string>()?.Trim(),
                        MANUAL = row.Cell(4).GetValue<string>()?.Trim(),
                        TOTAL_PRESENT = row.Cell(5).GetValue<decimal>(),
                        PRESENT_ON_WEEKLYOFF = row.Cell(6).GetValue<decimal>()
                    });
                }
            }

            try
            {
                if (newRows.Any())
                    await _context.EmpAttendanceMasters.AddRangeAsync(newRows);
                if (updatedRows.Any())
                    _context.EmpAttendanceMasters.UpdateRange(updatedRows);

                await _context.SaveChangesAsync();
                return BuildFetchSuccessResponse("EmpAttendanceMaster uploaded successfully", null);
            }
            catch (System.Exception ex)
            {
                _logger.LogError(ex, "Error uploading EmpAttendanceMaster");
                return BuildFetchErrorResponse($"Error uploading EmpAttendanceMaster: {ex.Message}", HttpStatusCode.BadRequest);
            }
        }
        public async Task<FetchAndResponse> GetAllEmpAttendanceMasterAsync()
        {
            try
            {
                var data = await _context.EmpAttendanceMasters.AsNoTracking().ToListAsync();
                if (data == null || data.Count < 1)
                    return BuildFetchErrorResponse("No Data Found", HttpStatusCode.NotFound);
                return BuildFetchSuccessResponse("Fetched all EmpAttendanceMaster records successfully", data);
            }
            catch (System.Exception ex)
            {
                return BuildFetchErrorResponse(ex.Message, HttpStatusCode.BadRequest);
            }
        }
        public async Task<FetchAndResponse> UploadEmpTDSTableAsync(IFormFile file)
        {
            var expectedHeaders = new[] { "E.CODE", "MTH", "TDS", "PTax", "Loan", "CashShort", "DieselDeduction", "Penality", "Lwf" };
            if (file == null || file.Length == 0)
                return BuildFetchErrorResponse("No file uploaded", HttpStatusCode.BadRequest);

            using var stream = file.OpenReadStream();
            using var workbook = new XLWorkbook(stream);
            var worksheet = workbook.Worksheet(1);

            // Validate headers
            for (int i = 0; i < expectedHeaders.Length; i++)
            {
                var cellValue = worksheet.Cell(1, i + 1).GetValue<string>().Trim();
                if (!string.Equals(cellValue, expectedHeaders[i], System.StringComparison.OrdinalIgnoreCase))
                    return BuildFetchErrorResponse($"Header mismatch at column {i + 1}: Expected '{expectedHeaders[i]}', found '{cellValue}'", HttpStatusCode.BadRequest);
            }
            if (worksheet.Row(1).CellsUsed().Count() != expectedHeaders.Length)
                return BuildFetchErrorResponse("Header count mismatch", HttpStatusCode.BadRequest);

            var rows = worksheet.RowsUsed().Skip(1).ToList();

            // Check for duplicate (E_CODE, MTH) in Excel
            var seenKeys = new HashSet<string>(System.StringComparer.OrdinalIgnoreCase);
            foreach (var row in rows)
            {
                var ecode = row.Cell(1).GetValue<string>()?.Trim();
                var mth = row.Cell(2).GetValue<string>()?.Trim();
                var key = $"{ecode}|{mth}";
                if (!seenKeys.Add(key))
                    return BuildFetchErrorResponse($"Duplicate combination of E_CODE '{ecode}' and MTH '{mth}' found in Excel.", HttpStatusCode.BadRequest);
            }

            // Upsert logic using (E_CODE, MTH) as key
            var keys = rows.Select(r => new {
                E_CODE = r.Cell(1).GetValue<string>()?.Trim(),
                MTH = r.Cell(2).GetValue<string>()?.Trim()
            }).ToList();

            var ecodes = keys.Select(k => k.E_CODE).Distinct().ToList();
            var mths = keys.Select(k => k.MTH).Distinct().ToList();

            // Fetch all possible matches from DB
            var existing = await _context.EmpTDSTables.AsQueryable()
                .Where(x => ecodes.Contains(x.E_CODE) && mths.Contains(x.MTH))
                .ToListAsync();

            // Build dictionary with composite key
            var existingDict = existing.ToDictionary(x => $"{x.E_CODE}|{x.MTH}", System.StringComparer.OrdinalIgnoreCase);

            var newRows = new List<EmpTDSTable>();
            var updatedRows = new List<EmpTDSTable>();

            foreach (var row in rows)
            {
                var ecode = row.Cell(1).GetValue<string>()?.Trim();
                var mth = row.Cell(2).GetValue<string>()?.Trim();
                if (string.IsNullOrEmpty(ecode) || string.IsNullOrEmpty(mth)) continue;
                var key = $"{ecode}|{mth}";

                if (existingDict.TryGetValue(key, out var existingRow))
                {
                    // Update only if cell is not empty
                    if (!string.IsNullOrWhiteSpace(row.Cell(3).GetValue<string>()))
                    existingRow.TDS = row.Cell(3).GetValue<decimal>();
                    if (!string.IsNullOrWhiteSpace(row.Cell(4).GetValue<string>()))
                    existingRow.PTax = row.Cell(4).GetValue<decimal>();
                    if (!string.IsNullOrWhiteSpace(row.Cell(5).GetValue<string>()))
                    existingRow.Loan = row.Cell(5).GetValue<decimal>();
                    if (!string.IsNullOrWhiteSpace(row.Cell(6).GetValue<string>()))
                    existingRow.CashShort = row.Cell(6).GetValue<decimal>();
                    if (!string.IsNullOrWhiteSpace(row.Cell(7).GetValue<string>()))
                    existingRow.DieselDeduction = row.Cell(7).GetValue<decimal>();
                    if (!string.IsNullOrWhiteSpace(row.Cell(8).GetValue<string>()))
                    existingRow.Penality = row.Cell(8).GetValue<decimal>();
                    if (!string.IsNullOrWhiteSpace(row.Cell(9).GetValue<string>()))
                    existingRow.Lwf = row.Cell(9).GetValue<decimal>();
                    existingRow.MTH = mth; // Ensure format
                    updatedRows.Add(existingRow);
                }
                else
                {
                    // Insert: only set value if cell is not empty, else default
                    newRows.Add(new EmpTDSTable
                    {
                        E_CODE = ecode,
                        MTH = mth,
                        TDS = !string.IsNullOrWhiteSpace(row.Cell(3).GetValue<string>()) ? row.Cell(3).GetValue<decimal>() : default(decimal),
                        PTax = !string.IsNullOrWhiteSpace(row.Cell(4).GetValue<string>()) ? row.Cell(4).GetValue<decimal>() : default(decimal),
                        Loan = !string.IsNullOrWhiteSpace(row.Cell(5).GetValue<string>()) ? row.Cell(5).GetValue<decimal>() : default(decimal),
                        CashShort = !string.IsNullOrWhiteSpace(row.Cell(6).GetValue<string>()) ? row.Cell(6).GetValue<decimal>() : default(decimal),
                        DieselDeduction = !string.IsNullOrWhiteSpace(row.Cell(7).GetValue<string>()) ? row.Cell(7).GetValue<decimal>() : default(decimal),
                        Penality = !string.IsNullOrWhiteSpace(row.Cell(8).GetValue<string>()) ? row.Cell(8).GetValue<decimal>() : default(decimal),
                        Lwf = !string.IsNullOrWhiteSpace(row.Cell(9).GetValue<string>()) ? row.Cell(9).GetValue<decimal>() : default(decimal)
                    });
                }
            }

            try
            {
                if (newRows.Any())
                    await _context.EmpTDSTables.AddRangeAsync(newRows);
                if (updatedRows.Any())
                    _context.EmpTDSTables.UpdateRange(updatedRows);

                await _context.SaveChangesAsync();
                return BuildFetchSuccessResponse("EmpTDSTable uploaded successfully", null);
            }
            catch (System.Exception ex)
            {
                _logger.LogError(ex, "Error uploading EmpTDSTable");
                return BuildFetchErrorResponse($"Error uploading EmpTDSTable: {ex.Message}", HttpStatusCode.BadRequest);
            }
        }
        public async Task<FetchAndResponse> GetAllEmpTDSTableAsync()
        {
            try
            {
                var data = await _context.EmpTDSTables.AsNoTracking().ToListAsync();
                if (data == null || data.Count < 1)
                    return BuildFetchErrorResponse("No Data Found", HttpStatusCode.NotFound);
                return BuildFetchSuccessResponse("Fetched all EmpTDSTable records successfully", data);
            }
            catch (System.Exception ex)
            {
                return BuildFetchErrorResponse(ex.Message, HttpStatusCode.BadRequest);
            }
        }
        public async Task<FetchAndResponse> UploadApplicabilityMasterAsync(IFormFile file)
        {
            var expectedHeaders = new[] { "E.CODE", "P.F. APPLICABLE", "EPS APPLICABLE", "P.TAX APPLICABLE", "ESIC APPLICABLE", "EXTRA DAY APPLICABLE" };
            if (file == null || file.Length == 0)
                return BuildFetchErrorResponse("No file uploaded", HttpStatusCode.BadRequest);

            using var stream = file.OpenReadStream();
            using var workbook = new XLWorkbook(stream);
            var worksheet = workbook.Worksheet(1);

            for (int i = 0; i < expectedHeaders.Length; i++)
            {
                var cellValue = worksheet.Cell(1, i + 1).GetValue<string>().Trim();
                if (!string.Equals(cellValue, expectedHeaders[i], StringComparison.OrdinalIgnoreCase))
                    return BuildFetchErrorResponse($"Header mismatch at column {i + 1}: Expected '{expectedHeaders[i]}', found '{cellValue}'", HttpStatusCode.BadRequest);
            }
            if (worksheet.Row(1).CellsUsed().Count() != expectedHeaders.Length)
                return BuildFetchErrorResponse("Header count mismatch", HttpStatusCode.BadRequest);

            var rows = worksheet.RowsUsed().Skip(1).ToList();
            var seenEcodes = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var row in rows)
            {
                var ecode = row.Cell(1).GetValue<string>()?.Trim();
                if (!seenEcodes.Add(ecode))
                    return BuildFetchErrorResponse($"Duplicate E_CODE '{ecode}' found in Excel.", HttpStatusCode.BadRequest);
            }

            var ecodes = rows.Select(r => r.Cell(1).GetValue<string>()?.Trim()).ToList();
            var existing = await _context.ApplicabilityMasters.AsQueryable()
                .Where(x => ecodes.Contains(x.E_CODE))
                .ToListAsync();
            var existingDict = existing.ToDictionary(x => x.E_CODE, StringComparer.OrdinalIgnoreCase);

            var newRows = new List<ApplicabilityMaster>();
            var updatedRows = new List<ApplicabilityMaster>();

            foreach (var row in rows)
            {
                var ecode = row.Cell(1).GetValue<string>()?.Trim();
                if (string.IsNullOrEmpty(ecode)) continue;

                if (existingDict.TryGetValue(ecode, out var existingRow))
                {
                    existingRow.PF_APPLICABLE = ParseYesNo(row.Cell(2).GetValue<string>());
                    existingRow.EPS_APPLICABLE = ParseYesNo(row.Cell(3).GetValue<string>());
                    existingRow.PTAX_APPLICABLE = ParseYesNo(row.Cell(4).GetValue<string>());
                    existingRow.ESIC_APPLICABLE = ParseYesNo(row.Cell(5).GetValue<string>());
                    existingRow.EXTRA_DAY_APPLICABLE = ParseYesNo(row.Cell(6).GetValue<string>());
                    updatedRows.Add(existingRow);
                }
                else
                {
                    newRows.Add(new ApplicabilityMaster
                    {
                        E_CODE = ecode,
                        PF_APPLICABLE = ParseYesNo(row.Cell(2).GetValue<string>()),
                        EPS_APPLICABLE = ParseYesNo(row.Cell(3).GetValue<string>()),
                        PTAX_APPLICABLE = ParseYesNo(row.Cell(4).GetValue<string>()),
                        ESIC_APPLICABLE = ParseYesNo(row.Cell(5).GetValue<string>()),
                        EXTRA_DAY_APPLICABLE = ParseYesNo(row.Cell(6).GetValue<string>())
                    });
                }
            }

            try
            {
                if (newRows.Any())
                    await _context.ApplicabilityMasters.AddRangeAsync(newRows);
                if (updatedRows.Any())
                    _context.ApplicabilityMasters.UpdateRange(updatedRows);

                await _context.SaveChangesAsync();
                return BuildFetchSuccessResponse("ApplicabilityMaster uploaded successfully", null);
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error uploading ApplicabilityMaster");
                return BuildFetchErrorResponse($"Error uploading ApplicabilityMaster: {ex.Message}", HttpStatusCode.BadRequest);
            }
        }
        public async Task<FetchAndResponse> GetAllApplicabilityMasterAsync()
        {
            try
            {
                var data = await _context.ApplicabilityMasters.AsNoTracking().ToListAsync();
                if (data == null || data.Count < 1)
                    return BuildFetchErrorResponse("No Data Found", HttpStatusCode.NotFound);
                return BuildFetchSuccessResponse("Fetched all ApplicabilityMaster records successfully", data);
            }
            catch (Exception ex)
            {
                return BuildFetchErrorResponse(ex.Message, HttpStatusCode.BadRequest);
            }
        }
        public async Task<FetchAndResponse> UploadEmpSalaryStructureAsync(IFormFile file)
        {
            var expectedHeaders = new[] { "E.CODE", "BASIC RATE", "HRA RATE", "DA RATE", "CCA RATE", "SPL ALLOWANCE RATE", "REIMB RATE", "Fuel_and_Maintainence", "Books_and_Periodicals", "Professional Attire", "Driver Wages", "MOBILE BIll", "Meal Voucher" };
            if (file == null || file.Length == 0)
                return BuildFetchErrorResponse("No file uploaded", HttpStatusCode.BadRequest);

            using var stream = file.OpenReadStream();
            using var workbook = new XLWorkbook(stream);
            var worksheet = workbook.Worksheet(1);

            for (int i = 0; i < expectedHeaders.Length; i++)
            {
                var cellValue = worksheet.Cell(1, i + 1).GetValue<string>().Trim();
                if (!string.Equals(cellValue, expectedHeaders[i], StringComparison.OrdinalIgnoreCase))
                    return BuildFetchErrorResponse($"Header mismatch at column {i + 1}: Expected '{expectedHeaders[i]}', found '{cellValue}'", HttpStatusCode.BadRequest);
            }
            if (worksheet.Row(1).CellsUsed().Count() != expectedHeaders.Length)
                return BuildFetchErrorResponse("Header count mismatch", HttpStatusCode.BadRequest);

            var rows = worksheet.RowsUsed().Skip(1).ToList();
            var seenEcodes = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var row in rows)
            {
                var ecode = row.Cell(1).GetValue<string>()?.Trim();
                if (!seenEcodes.Add(ecode))
                    return BuildFetchErrorResponse($"Duplicate E_CODE '{ecode}' found in Excel.", HttpStatusCode.BadRequest);
            }

            var ecodes = rows.Select(r => r.Cell(1).GetValue<string>()?.Trim()).ToList();
            var existing = await _context.EmpSalaryStructures.AsQueryable()
                .Where(x => ecodes.Contains(x.E_CODE))
                .ToListAsync();
            var existingDict = existing.ToDictionary(x => x.E_CODE, StringComparer.OrdinalIgnoreCase);

            var newRows = new List<EmpSalaryStructure>();
            var updatedRows = new List<EmpSalaryStructure>();

            foreach (var row in rows)
            {
                var ecode = row.Cell(1).GetValue<string>()?.Trim();
                if (string.IsNullOrEmpty(ecode)) continue;

                if (existingDict.TryGetValue(ecode, out var existingRow))
                {
                    existingRow.BASIC_RATE = row.Cell(2).GetValue<decimal>();
                    existingRow.HRA_RATE = row.Cell(3).GetValue<decimal>();
                    existingRow.DA_RATE = row.Cell(4).GetValue<decimal>();
                    existingRow.CCA_RATE = row.Cell(5).GetValue<decimal>();
                    existingRow.SPL_ALLOWANCE_RATE = row.Cell(6).GetValue<decimal>();
                    existingRow.REIMB_RATE = row.Cell(7).GetValue<decimal>();
                    existingRow.Fuel_and_Maintainence = row.Cell(8).GetValue<decimal>();
                    existingRow.Books_and_Periodicals = row.Cell(9).GetValue<decimal>();
                    existingRow.ProfessionalAttire = row.Cell(10).GetValue<decimal>();
                    existingRow.DriverWages = row.Cell(11).GetValue<decimal>();
                    existingRow.MOBILE_BILL = row.Cell(12).GetValue<decimal>();
                    existingRow.MealVoucher = row.Cell(13).GetValue<decimal>();
                    updatedRows.Add(existingRow);
                }
                else
                {
                    newRows.Add(new EmpSalaryStructure
                    {
                        E_CODE = ecode,
                        BASIC_RATE = row.Cell(2).GetValue<decimal>(),
                        HRA_RATE = row.Cell(3).GetValue<decimal>(),
                        DA_RATE = row.Cell(4).GetValue<decimal>(),
                        CCA_RATE = row.Cell(5).GetValue<decimal>(),
                        SPL_ALLOWANCE_RATE = row.Cell(6).GetValue<decimal>(),
                        REIMB_RATE = row.Cell(7).GetValue<decimal>(),
                        Fuel_and_Maintainence = row.Cell(8).GetValue<decimal>(),
                        Books_and_Periodicals = row.Cell(9).GetValue<decimal>(),
                        ProfessionalAttire = row.Cell(10).GetValue<decimal>(),
                        DriverWages = row.Cell(11).GetValue<decimal>(),
                        MOBILE_BILL = row.Cell(12).GetValue<decimal>(),
                        MealVoucher = row.Cell(13).GetValue<decimal>()
                    });
                }
            }

            try
            {
                if (newRows.Any())
                    await _context.EmpSalaryStructures.AddRangeAsync(newRows);
                if (updatedRows.Any())
                    _context.EmpSalaryStructures.UpdateRange(updatedRows);

                await _context.SaveChangesAsync();
                return BuildFetchSuccessResponse("EmpSalaryStructure uploaded successfully", null);
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error uploading EmpSalaryStructure");
                return BuildFetchErrorResponse($"Error uploading EmpSalaryStructure: {ex.Message}", HttpStatusCode.BadRequest);
            }
        }
        public async Task<FetchAndResponse> GetAllEmpSalaryStructureAsync()
        {
            try
            {
                var data = await _context.EmpSalaryStructures.AsNoTracking().ToListAsync();
                if (data == null || data.Count < 1)
                    return BuildFetchErrorResponse("No Data Found", HttpStatusCode.NotFound);
                return BuildFetchSuccessResponse("Fetched all EmpSalaryStructure records successfully", data);
            }
            catch (Exception ex)
            {
                return BuildFetchErrorResponse(ex.Message, HttpStatusCode.BadRequest);
            }
        }
        public async Task<FetchAndResponse> UploadLeaveOpeningBalTableAsync(IFormFile file)
        {
            try
            {
                var expectedHeaders = new[] { "E.CODE", "MONTH", "EL", "CL", "COMP OFF", "SL" };
                if (file == null || file.Length == 0)
                    return BuildFetchErrorResponse("No file uploaded", HttpStatusCode.BadRequest);

                using var stream = file.OpenReadStream();
                using var workbook = new XLWorkbook(stream);
                var worksheet = workbook.Worksheet(1);

                // Validate headers
                for (int i = 0; i < expectedHeaders.Length; i++)
                {
                    var cellValue = worksheet.Cell(1, i + 1).GetValue<string>().Trim();
                    if (!string.Equals(cellValue, expectedHeaders[i], StringComparison.OrdinalIgnoreCase))
                        return BuildFetchErrorResponse($"Header mismatch at column {i + 1}: Expected '{expectedHeaders[i]}', found '{cellValue}'", HttpStatusCode.BadRequest);
                }
                if (worksheet.Row(1).CellsUsed().Count() != expectedHeaders.Length)
                    return BuildFetchErrorResponse("Header count mismatch", HttpStatusCode.BadRequest);

                // Read rows, skipping header
                var rows = worksheet.RowsUsed().Skip(1).ToList();

                // Detect duplicates in Excel based on (E_CODE, MONTH)
                var seenKeys = new HashSet<(string, string)>();
                foreach (var row in rows)
                {
                    var ecode = row.Cell(1).GetValue<string>()?.Trim();
                    var month = row.Cell(2).GetValue<string>()?.Trim();
                    if (string.IsNullOrEmpty(ecode) || string.IsNullOrEmpty(month))
                        return BuildFetchErrorResponse("E_CODE and MONTH cannot be empty.", HttpStatusCode.BadRequest);

                    var key = (ecode.ToLower(), month.ToLower());
                    if (!seenKeys.Add(key))
                        return BuildFetchErrorResponse($"Duplicate (E_CODE, MONTH) '{ecode}, {month}' found in Excel.", HttpStatusCode.BadRequest);
                }

                var keyStrings = rows
    .Select(r => $"{r.Cell(1).GetValue<string>()?.Trim().ToLower()}|{r.Cell(2).GetValue<string>()?.Trim().ToLower()}")
    .ToList();

                var existing = await _context.LeaveOpeningBalTables
                    .Where(x => keyStrings.Contains(x.E_CODE.ToLower() + "|" + x.MONTH.ToLower()))
                    .ToListAsync();


                // Build dictionary with (E_CODE, MONTH) as key
                var existingDict = existing.ToDictionary(
                    x => (x.E_CODE.ToLower(), x.MONTH.ToLower())
                );

                var newRows = new List<LeaveOpeningBalTable>();
                var updatedRows = new List<LeaveOpeningBalTable>();

                // Process each Excel row
                foreach (var row in rows)
                {
                    var ecode = row.Cell(1).GetValue<string>()?.Trim();
                    var month = row.Cell(2).GetValue<string>()?.Trim();
                    if (string.IsNullOrEmpty(ecode) || string.IsNullOrEmpty(month)) continue;

                    decimal elVal, clVal, compOffVal, slVal;
                    bool hasEL = decimal.TryParse(row.Cell(3).GetValue<string>(), out elVal);
                    bool hasCL = decimal.TryParse(row.Cell(4).GetValue<string>(), out clVal);
                    bool hasCompOff = decimal.TryParse(row.Cell(5).GetValue<string>(), out compOffVal);
                    bool hasSL = decimal.TryParse(row.Cell(6).GetValue<string>(), out slVal);

                    var key = (ecode.ToLower(), month.ToLower());

                    if (existingDict.TryGetValue(key, out var existingRow))
                    {
                        if (hasEL) existingRow.EL = elVal;
                        if (hasCL) existingRow.CL = clVal;
                        if (hasCompOff) existingRow.COMP_OFF = compOffVal;
                        if (hasSL) existingRow.SL = slVal;
                        updatedRows.Add(existingRow);
                    }
                    else
                    {
                        newRows.Add(new LeaveOpeningBalTable
                        {
                            E_CODE = ecode,
                            MONTH = month,
                            EL = hasEL ? elVal : 0,
                            CL = hasCL ? clVal : 0,
                            COMP_OFF = hasCompOff ? compOffVal : 0,
                            SL = hasSL ? slVal : 0
                        });
                    }
                }

                try
                {
                    if (newRows.Any())
                        await _context.LeaveOpeningBalTables.AddRangeAsync(newRows);
                    if (updatedRows.Any())
                        _context.LeaveOpeningBalTables.UpdateRange(updatedRows);

                    await _context.SaveChangesAsync();
                    return BuildFetchSuccessResponse("LeaveOpeningBalTable uploaded successfully", null);
                }
                catch (Exception ex)
                {
                    _logger.LogError(ex, "Error uploading LeaveOpeningBalTable");
                    return BuildFetchErrorResponse($"Error uploading LeaveOpeningBalTable: {ex.Message}", HttpStatusCode.BadRequest);
                }
            }
            catch (Exception ex)
            {
                return BuildFetchErrorResponse($"Error uploading LeaveOpeningBalTable: {ex.Message}", HttpStatusCode.BadRequest);
            }
        }
        public async Task<FetchAndResponse> GetAllLeaveOpeningBalTableAsync()
        {
            try
            {
                var data = await _context.vw_LeaveOpeningBalTables.AsNoTracking().ToListAsync();
                if (data == null || data.Count < 1)
                    return BuildFetchErrorResponse("No Data Found", HttpStatusCode.NotFound);
                return BuildFetchSuccessResponse("Fetched all LeaveOpeningBalTable records successfully", data);
            }
            catch (Exception ex)
            {
                return BuildFetchErrorResponse(ex.Message, HttpStatusCode.BadRequest);
            }
        }
        public async Task<FetchAndResponse> UploadEmpPersonalDetailsAsync(IFormFile file)
        {
            var expectedHeaders = new[] { "E.CODE", "NAME", "GENDER", "FATHER NAME", "MOBILE NO", "ADDRESS DETAIL", "D.O.B" };
            if (file == null || file.Length == 0)
                return BuildFetchErrorResponse("No file uploaded", HttpStatusCode.BadRequest);

            using var stream = file.OpenReadStream();
            using var workbook = new XLWorkbook(stream);
            var worksheet = workbook.Worksheet(1);

            for (int i = 0; i < expectedHeaders.Length; i++)
            {
                var cellValue = worksheet.Cell(1, i + 1).GetValue<string>().Trim();
                if (!string.Equals(cellValue, expectedHeaders[i], StringComparison.OrdinalIgnoreCase))
                    return BuildFetchErrorResponse($"Header mismatch at column {i + 1}: Expected '{expectedHeaders[i]}', found '{cellValue}'", HttpStatusCode.BadRequest);
            }
            if (worksheet.Row(1).CellsUsed().Count() != expectedHeaders.Length)
                return BuildFetchErrorResponse("Header count mismatch", HttpStatusCode.BadRequest);

            var rows = worksheet.RowsUsed().Skip(1).ToList();
            var seenEcodes = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var row in rows)
            {
                var ecode = row.Cell(1).GetValue<string>()?.Trim();
                if (!seenEcodes.Add(ecode))
                    return BuildFetchErrorResponse($"Duplicate E_CODE '{ecode}' found in Excel.", HttpStatusCode.BadRequest);
            }

            var ecodes = rows.Select(r => r.Cell(1).GetValue<string>()?.Trim()).ToList();
            var existing = await _context.EmpPersonalDetails.AsQueryable()
                .Where(x => ecodes.Contains(x.E_CODE))
                .ToListAsync();
            var existingDict = existing.ToDictionary(x => x.E_CODE, StringComparer.OrdinalIgnoreCase);

            var newRows = new List<EmpPersonalDetail>();
            var updatedRows = new List<EmpPersonalDetail>();

            foreach (var row in rows)
            {
                var ecode = row.Cell(1).GetValue<string>()?.Trim();
                if (string.IsNullOrEmpty(ecode)) continue;

                if (existingDict.TryGetValue(ecode, out var existingRow))
                {
                    existingRow.NAME = row.Cell(2).GetValue<string>()?.Trim();
                    existingRow.GENDER = row.Cell(3).GetValue<string>()?.Trim();
                    existingRow.FATHER_NAME = row.Cell(4).GetValue<string>()?.Trim();
                    existingRow.MOBILE_NO = row.Cell(5).GetValue<string>()?.Trim();
                    existingRow.ADDRESS_DETAIL = row.Cell(6).GetValue<string>()?.Trim();
                    existingRow.D_O_B = row.Cell(7).GetValue<DateTime>();
                    updatedRows.Add(existingRow);
                }
                else
                {
                    newRows.Add(new EmpPersonalDetail
                    {
                        E_CODE = ecode,
                        NAME = row.Cell(2).GetValue<string>()?.Trim(),
                        GENDER = row.Cell(3).GetValue<string>()?.Trim(),
                        FATHER_NAME = row.Cell(4).GetValue<string>()?.Trim(),
                        MOBILE_NO = row.Cell(5).GetValue<string>()?.Trim(),
                        ADDRESS_DETAIL = row.Cell(6).GetValue<string>()?.Trim(),
                        D_O_B = row.Cell(7).GetValue<DateTime>()
                    });
                }
            }

            try
            {
                if (newRows.Any())
                    await _context.EmpPersonalDetails.AddRangeAsync(newRows);
                if (updatedRows.Any())
                    _context.EmpPersonalDetails.UpdateRange(updatedRows);

                await _context.SaveChangesAsync();
                return BuildFetchSuccessResponse("EmpPersonalDetails uploaded successfully", null);
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error uploading EmpPersonalDetails");
                return BuildFetchErrorResponse($"Error uploading EmpPersonalDetails: {ex.Message}", HttpStatusCode.BadRequest);
            }
        }
        public async Task<FetchAndResponse> GetAllEmpPersonalDetailsAsync()
        {
            try
            {
                var data = await _context.EmpPersonalDetails.AsNoTracking().ToListAsync();
                if (data == null || data.Count < 1)
                    return BuildFetchErrorResponse("No Data Found", HttpStatusCode.NotFound);
                return BuildFetchSuccessResponse("Fetched all EmpPersonalDetails records successfully", data);
            }
            catch (Exception ex)
            {
                return BuildFetchErrorResponse(ex.Message, HttpStatusCode.BadRequest);
            }
        }
        public async Task<FetchAndResponse> UploadEmpStatutoryDetailsAsync(IFormFile file)
        {
            var expectedHeaders = new[] { "E.CODE", "Name of Bank", "IFSC Code", "A/c No.", "U.A.N NO", "P.F.NO.", "E.S.I NO", "PAN NO", "AADHAR NO" };
            if (file == null || file.Length == 0)
                return BuildFetchErrorResponse("No file uploaded", HttpStatusCode.BadRequest);

            using var stream = file.OpenReadStream();
            using var workbook = new XLWorkbook(stream);
            var worksheet = workbook.Worksheet(1);

            for (int i = 0; i < expectedHeaders.Length; i++)
            {
                var cellValue = worksheet.Cell(1, i + 1).GetValue<string>().Trim();
                if (!string.Equals(cellValue, expectedHeaders[i], StringComparison.OrdinalIgnoreCase))
                    return BuildFetchErrorResponse($"Header mismatch at column {i + 1}: Expected '{expectedHeaders[i]}', found '{cellValue}'", HttpStatusCode.BadRequest);
            }
            if (worksheet.Row(1).CellsUsed().Count() != expectedHeaders.Length)
                return BuildFetchErrorResponse("Header count mismatch", HttpStatusCode.BadRequest);

            var rows = worksheet.RowsUsed().Skip(1).ToList();
            var seenEcodes = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var row in rows)
            {
                var ecode = row.Cell(1).GetValue<string>()?.Trim();
                if (!seenEcodes.Add(ecode))
                    return BuildFetchErrorResponse($"Duplicate E_CODE '{ecode}' found in Excel.", HttpStatusCode.BadRequest);
            }

            var ecodes = rows.Select(r => r.Cell(1).GetValue<string>()?.Trim()).ToList();
            var existing = await _context.EmpStatutoryDetails.AsQueryable()
                .Where(x => ecodes.Contains(x.E_CODE))
                .ToListAsync();
            var existingDict = existing.ToDictionary(x => x.E_CODE, StringComparer.OrdinalIgnoreCase);

            var newRows = new List<EmpStatutoryDetail>();
            var updatedRows = new List<EmpStatutoryDetail>();

            foreach (var row in rows)
            {
                var ecode = row.Cell(1).GetValue<string>()?.Trim();
                if (string.IsNullOrEmpty(ecode)) continue;

                if (existingDict.TryGetValue(ecode, out var existingRow))
                {
                    existingRow.Name_of_Bank = row.Cell(2).GetValue<string>()?.Trim();
                    existingRow.IFSC_Code = row.Cell(3).GetValue<string>()?.Trim();
                    existingRow.AC_NO = row.Cell(4).GetValue<string>()?.Trim();
                    existingRow.UAN_NO = row.Cell(5).GetValue<string>()?.Trim();
                    existingRow.PF_NO = row.Cell(6).GetValue<string>()?.Trim();
                    existingRow.ESI_NO = row.Cell(7).GetValue<string>()?.Trim();
                    existingRow.PAN_NO = row.Cell(8).GetValue<string>()?.Trim();
                    existingRow.AADHAR_NO = row.Cell(9).GetValue<string>()?.Trim();
                    updatedRows.Add(existingRow);
                }
                else
                {
                    newRows.Add(new EmpStatutoryDetail
                    {
                        E_CODE = ecode,
                        Name_of_Bank = row.Cell(2).GetValue<string>()?.Trim(),
                        IFSC_Code = row.Cell(3).GetValue<string>()?.Trim(),
                        AC_NO = row.Cell(4).GetValue<string>()?.Trim(),
                        UAN_NO = row.Cell(5).GetValue<string>()?.Trim(),
                        PF_NO = row.Cell(6).GetValue<string>()?.Trim(),
                        ESI_NO = row.Cell(7).GetValue<string>()?.Trim(),
                        PAN_NO = row.Cell(8).GetValue<string>()?.Trim(),
                        AADHAR_NO = row.Cell(9).GetValue<string>()?.Trim()
                    });
                }
            }

            try
            {
                if (newRows.Any())
                    await _context.EmpStatutoryDetails.AddRangeAsync(newRows);
                if (updatedRows.Any())
                    _context.EmpStatutoryDetails.UpdateRange(updatedRows);

                await _context.SaveChangesAsync();
                return BuildFetchSuccessResponse("EmpStatutoryDetails uploaded successfully", null);
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error uploading EmpStatutoryDetails");
                return BuildFetchErrorResponse($"Error uploading EmpStatutoryDetails: {ex.Message}", HttpStatusCode.BadRequest);
            }
        }
        public async Task<FetchAndResponse> GetAllEmpStatutoryDetailsAsync()
        {
            try
            {
                var data = await _context.EmpStatutoryDetails.AsNoTracking().ToListAsync();
                if (data == null || data.Count < 1)
                    return BuildFetchErrorResponse("No Data Found", HttpStatusCode.NotFound);
                return BuildFetchSuccessResponse("Fetched all EmpStatutoryDetails records successfully", data);
            }
            catch (Exception ex)
            {
                return BuildFetchErrorResponse(ex.Message, HttpStatusCode.BadRequest);
            }
        }
        public async Task<FetchAndResponse> UploadEmpDegreeQualificationAsync(IFormFile file)
        {
            var expectedHeaders = new[] { "E.CODE", "NAME OF THE DEGREE", "YEAR OF PASSING", "GRADE" };
            if (file == null || file.Length == 0)
                return BuildFetchErrorResponse("No file uploaded", HttpStatusCode.BadRequest);

            using var stream = file.OpenReadStream();
            using var workbook = new XLWorkbook(stream);
            var worksheet = workbook.Worksheet(1);

            for (int i = 0; i < expectedHeaders.Length; i++)
            {
                var cellValue = worksheet.Cell(1, i + 1).GetValue<string>().Trim();
                if (!string.Equals(cellValue, expectedHeaders[i], StringComparison.OrdinalIgnoreCase))
                    return BuildFetchErrorResponse($"Header mismatch at column {i + 1}: Expected '{expectedHeaders[i]}', found '{cellValue}'", HttpStatusCode.BadRequest);
            }
            if (worksheet.Row(1).CellsUsed().Count() != expectedHeaders.Length)
                return BuildFetchErrorResponse("Header count mismatch", HttpStatusCode.BadRequest);

            var rows = worksheet.RowsUsed().Skip(1).ToList();
            var seenEcodes = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var row in rows)
            {
                var ecode = row.Cell(1).GetValue<string>()?.Trim();
                if (!seenEcodes.Add(ecode))
                    return BuildFetchErrorResponse($"Duplicate E_CODE '{ecode}' found in Excel.", HttpStatusCode.BadRequest);
            }

            var ecodes = rows.Select(r => r.Cell(1).GetValue<string>()?.Trim()).ToList();
            var existing = await _context.EmpDegreeQualifications.AsQueryable()
                .Where(x => ecodes.Contains(x.E_CODE))
                .ToListAsync();
            var existingDict = existing.ToDictionary(x => x.E_CODE, StringComparer.OrdinalIgnoreCase);

            var newRows = new List<EmpDegreeQualification>();
            var updatedRows = new List<EmpDegreeQualification>();

            foreach (var row in rows)
            {
                var ecode = row.Cell(1).GetValue<string>()?.Trim();
                if (string.IsNullOrEmpty(ecode)) continue;

                if (existingDict.TryGetValue(ecode, out var existingRow))
                {
                    existingRow.NAME_OF_THE_DEGREE = row.Cell(2).GetValue<string>()?.Trim();
                    existingRow.YEAR_OF_PASSING = row.Cell(3).GetValue<string>();
                    existingRow.GRADE = row.Cell(4).GetValue<string>()?.Trim();
                    updatedRows.Add(existingRow);
                }
                else
                {
                    newRows.Add(new EmpDegreeQualification
                    {
                        E_CODE = ecode,
                        NAME_OF_THE_DEGREE = row.Cell(2).GetValue<string>()?.Trim(),
                        YEAR_OF_PASSING = row.Cell(3).GetValue<string>(),
                        GRADE = row.Cell(4).GetValue<string>()?.Trim()
                    });
                }
            }

            try
            {
                if (newRows.Any())
                    await _context.EmpDegreeQualifications.AddRangeAsync(newRows);
                if (updatedRows.Any())
                    _context.EmpDegreeQualifications.UpdateRange(updatedRows);

                await _context.SaveChangesAsync();
                return BuildFetchSuccessResponse("EmpDegreeQualification uploaded successfully", null);
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error uploading EmpDegreeQualification");
                return BuildFetchErrorResponse($"Error uploading EmpDegreeQualification: {ex.Message}", HttpStatusCode.BadRequest);
            }
        }
        public async Task<FetchAndResponse> GetAllEmpDegreeQualificationAsync()
        {
            try
            {
                var data = await _context.EmpDegreeQualifications.AsNoTracking().ToListAsync();
                if (data == null || data.Count < 1)
                    return BuildFetchErrorResponse("No Data Found", HttpStatusCode.NotFound);
                return BuildFetchSuccessResponse("Fetched all EmpDegreeQualification records successfully", data);
            }
            catch (Exception ex)
            {
                return BuildFetchErrorResponse(ex.Message, HttpStatusCode.BadRequest);
            }
        }
        public async Task<FetchAndResponse> UploadEmpPastExperienceDetailsAsync(IFormFile file)
        {
            var expectedHeaders = new[] { "E.CODE", "COMP S.NO.", "COMP NAME", "LOCATION", "DESIGNATION", "FROM DATE", "TO DATE", "LAST CTC" };
            if (file == null || file.Length == 0)
                return BuildFetchErrorResponse("No file uploaded", HttpStatusCode.BadRequest);

            using var stream = file.OpenReadStream();
            using var workbook = new XLWorkbook(stream);
            var worksheet = workbook.Worksheet(1);

            for (int i = 0; i < expectedHeaders.Length; i++)
            {
                var cellValue = worksheet.Cell(1, i + 1).GetValue<string>().Trim();
                if (!string.Equals(cellValue, expectedHeaders[i], StringComparison.OrdinalIgnoreCase))
                    return BuildFetchErrorResponse($"Header mismatch at column {i + 1}: Expected '{expectedHeaders[i]}', found '{cellValue}'", HttpStatusCode.BadRequest);
            }
            if (worksheet.Row(1).CellsUsed().Count() != expectedHeaders.Length)
                return BuildFetchErrorResponse("Header count mismatch", HttpStatusCode.BadRequest);

            var rows = worksheet.RowsUsed().Skip(1).ToList();
            var seenEcodes = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var row in rows)
            {
                var ecode = row.Cell(1).GetValue<string>()?.Trim();
                if (!seenEcodes.Add(ecode))
                    return BuildFetchErrorResponse($"Duplicate E_CODE '{ecode}' found in Excel.", HttpStatusCode.BadRequest);
            }

            var ecodes = rows.Select(r => r.Cell(1).GetValue<string>()?.Trim()).ToList();
            var existing = await _context.EmpPastExperienceDetails.AsQueryable()
                .Where(x => ecodes.Contains(x.E_CODE))
                .ToListAsync();
            var existingDict = existing.ToDictionary(x => x.E_CODE, StringComparer.OrdinalIgnoreCase);

            var newRows = new List<EmpPastExperienceDetail>();
            var updatedRows = new List<EmpPastExperienceDetail>();

            foreach (var row in rows)
            {
                var ecode = row.Cell(1).GetValue<string>()?.Trim();
                if (string.IsNullOrEmpty(ecode)) continue;

                if (existingDict.TryGetValue(ecode, out var existingRow))
                {
                    existingRow.COMP_S_NO = row.Cell(2).GetValue<string>()?.Trim();
                    existingRow.COMP_NAME = row.Cell(3).GetValue<string>()?.Trim();
                    existingRow.LOCATION = row.Cell(4).GetValue<string>()?.Trim();
                    existingRow.DESIGNATION = row.Cell(5).GetValue<string>()?.Trim();
                    existingRow.FROM_DATE = row.Cell(6).GetValue<DateTime>();
                    existingRow.TO_DATE = row.Cell(7).GetValue<DateTime>();
                    existingRow.LAST_CTC = row.Cell(8).GetValue<decimal>();
                    updatedRows.Add(existingRow);
                }
                else
                {
                    newRows.Add(new EmpPastExperienceDetail
                    {
                        E_CODE = ecode,
                        COMP_S_NO = row.Cell(2).GetValue<string>()?.Trim(),
                        COMP_NAME = row.Cell(3).GetValue<string>()?.Trim(),
                        LOCATION = row.Cell(4).GetValue<string>()?.Trim(),
                        DESIGNATION = row.Cell(5).GetValue<string>()?.Trim(),
                        FROM_DATE = row.Cell(6).GetValue<DateTime>(),
                        TO_DATE = row.Cell(7).GetValue<DateTime>(),
                        LAST_CTC = row.Cell(8).GetValue<decimal>()
                    });
                }
            }

            try
            {
                if (newRows.Any())
                    await _context.EmpPastExperienceDetails.AddRangeAsync(newRows);
                if (updatedRows.Any())
                    _context.EmpPastExperienceDetails.UpdateRange(updatedRows);

                await _context.SaveChangesAsync();
                return BuildFetchSuccessResponse("EmpPastExperienceDetails uploaded successfully", null);
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error uploading EmpPastExperienceDetails");
                return BuildFetchErrorResponse($"Error uploading EmpPastExperienceDetails: {ex.Message}", HttpStatusCode.BadRequest);
            }
        }
        public async Task<FetchAndResponse> GetAllEmpPastExperienceDetailsAsync()
        {
            try
            {
                var data = await _context.EmpPastExperienceDetails.AsNoTracking().ToListAsync();
                if (data == null || data.Count < 1)
                    return BuildFetchErrorResponse("No Data Found", HttpStatusCode.NotFound);
                return BuildFetchSuccessResponse("Fetched all EmpPastExperienceDetails records successfully", data);
            }
            catch (Exception ex)
            {
                return BuildFetchErrorResponse(ex.Message, HttpStatusCode.BadRequest);
            }
        }
        public async Task<FetchAndResponse> UploadEmpJoiningReleavingDetailsAsync(IFormFile file)
        {
            var expectedHeaders = new[] { "E.CODE", "JOINING DATE", "RELEAVING DATE", "JOINED LOCATION", "JOINED DEPARTMENT", "JOINED DESIGNATION", "STORE CODE" };
            if (file == null || file.Length == 0)
                return BuildFetchErrorResponse("No file uploaded", HttpStatusCode.BadRequest);

            using var stream = file.OpenReadStream();
            using var workbook = new XLWorkbook(stream);
            var worksheet = workbook.Worksheet(1);

            for (int i = 0; i < expectedHeaders.Length; i++)
            {
                var cellValue = worksheet.Cell(1, i + 1).GetValue<string>().Trim();
                if (!string.Equals(cellValue, expectedHeaders[i], StringComparison.OrdinalIgnoreCase))
                    return BuildFetchErrorResponse($"Header mismatch at column {i + 1}: Expected '{expectedHeaders[i]}', found '{cellValue}'", HttpStatusCode.BadRequest);
            }
            if (worksheet.Row(1).CellsUsed().Count() != expectedHeaders.Length)
                return BuildFetchErrorResponse("Header count mismatch", HttpStatusCode.BadRequest);

            var rows = worksheet.RowsUsed().Skip(1).ToList();
            var seenEcodes = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var row in rows)
            {
                var ecode = row.Cell(1).GetValue<string>()?.Trim();
                if (!seenEcodes.Add(ecode))
                    return BuildFetchErrorResponse($"Duplicate E_CODE '{ecode}' found in Excel.", HttpStatusCode.BadRequest);
            }

            var ecodes = rows.Select(r => r.Cell(1).GetValue<string>()?.Trim()).ToList();
            var existing = await _context.EmpJoiningReleavingDetails.AsQueryable()
                .Where(x => ecodes.Contains(x.E_CODE))
                .ToListAsync();
            var existingDict = existing.ToDictionary(x => x.E_CODE, StringComparer.OrdinalIgnoreCase);

            var newRows = new List<EmpJoiningReleavingDetail>();
            var updatedRows = new List<EmpJoiningReleavingDetail>();

            foreach (var row in rows)
            {
                var ecode = row.Cell(1).GetValue<string>()?.Trim();
                if (string.IsNullOrEmpty(ecode)) continue;

                if (existingDict.TryGetValue(ecode, out var existingRow))
                {
                    existingRow.JOINING_DATE = row.Cell(2).GetValue<DateTime>();
                    existingRow.RELEAVING_DATE = row.Cell(3).GetValue<DateTime>();
                    existingRow.JOINED_LOCATION = row.Cell(4).GetValue<string>()?.Trim();
                    existingRow.JOINED_DEPARTMENT = row.Cell(5).GetValue<string>()?.Trim();
                    existingRow.JOINED_DESIGNATION = row.Cell(6).GetValue<string>()?.Trim();
                    existingRow.STORE_CODE = row.Cell(7).GetValue<string>()?.Trim();
                    updatedRows.Add(existingRow);
                }
                else
                {
                    newRows.Add(new EmpJoiningReleavingDetail
                    {
                        E_CODE = ecode,
                        JOINING_DATE = row.Cell(2).GetValue<DateTime>(),
                        RELEAVING_DATE = row.Cell(3).GetValue<DateTime>(),
                        JOINED_LOCATION = row.Cell(4).GetValue<string>()?.Trim(),
                        JOINED_DEPARTMENT = row.Cell(5).GetValue<string>()?.Trim(),
                        JOINED_DESIGNATION = row.Cell(6).GetValue<string>()?.Trim(),
                        STORE_CODE = row.Cell(7).GetValue<string>()?.Trim()
                    });
                }
            }

            try
            {
                if (newRows.Any())
                    await _context.EmpJoiningReleavingDetails.AddRangeAsync(newRows);
                if (updatedRows.Any())
                    _context.EmpJoiningReleavingDetails.UpdateRange(updatedRows);

                await _context.SaveChangesAsync();
                return BuildFetchSuccessResponse("EmpJoiningReleavingDetails uploaded successfully", null);
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error uploading EmpJoiningReleavingDetails");
                return BuildFetchErrorResponse($"Error uploading EmpJoiningReleavingDetails: {ex.Message}", HttpStatusCode.BadRequest);
            }
        }
        public async Task<FetchAndResponse> GetAllEmpJoiningReleavingDetailsAsync()
        {
            try
            {
                var data = await _context.EmpJoiningReleavingDetails.AsNoTracking().ToListAsync();
                if (data == null || data.Count < 1)
                    return BuildFetchErrorResponse("No Data Found", HttpStatusCode.NotFound);
                return BuildFetchSuccessResponse("Fetched all EmpJoiningReleavingDetails records successfully", data);
            }
            catch (Exception ex)
            {
                return BuildFetchErrorResponse(ex.Message, HttpStatusCode.BadRequest);
            }
        }
        public async Task<FetchAndResponse> UploadEmpRevisedDeptDesgLocDetailsAsync(IFormFile file)
        {
            var expectedHeaders = new[] { "E.CODE", "NEW DEPARTMENT", "NEW DESIGNATION", "POSTED LOCATION", "POSTED DT" };
            if (file == null || file.Length == 0)
                return BuildFetchErrorResponse("No file uploaded", HttpStatusCode.BadRequest);

            using var stream = file.OpenReadStream();
            using var workbook = new XLWorkbook(stream);
            var worksheet = workbook.Worksheet(1);

            for (int i = 0; i < expectedHeaders.Length; i++)
            {
                var cellValue = worksheet.Cell(1, i + 1).GetValue<string>().Trim();
                if (!string.Equals(cellValue, expectedHeaders[i], StringComparison.OrdinalIgnoreCase))
                    return BuildFetchErrorResponse($"Header mismatch at column {i + 1}: Expected '{expectedHeaders[i]}', found '{cellValue}'", HttpStatusCode.BadRequest);
            }
            if (worksheet.Row(1).CellsUsed().Count() != expectedHeaders.Length)
                return BuildFetchErrorResponse("Header count mismatch", HttpStatusCode.BadRequest);

            var rows = worksheet.RowsUsed().Skip(1).ToList();
            var seenEcodes = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var row in rows)
            {
                var ecode = row.Cell(1).GetValue<string>()?.Trim();
                if (!seenEcodes.Add(ecode))
                    return BuildFetchErrorResponse($"Duplicate E_CODE '{ecode}' found in Excel.", HttpStatusCode.BadRequest);
            }

            var ecodes = rows.Select(r => r.Cell(1).GetValue<string>()?.Trim()).ToList();
            var existing = await _context.EmpRevisedDeptDesgLocDetails.AsQueryable()
                .Where(x => ecodes.Contains(x.E_CODE))
                .ToListAsync();
            var existingDict = existing.ToDictionary(x => x.E_CODE, StringComparer.OrdinalIgnoreCase);

            var newRows = new List<EmpRevisedDeptDesgLocDetail>();
            var updatedRows = new List<EmpRevisedDeptDesgLocDetail>();

            foreach (var row in rows)
            {
                var ecode = row.Cell(1).GetValue<string>()?.Trim();
                if (string.IsNullOrEmpty(ecode)) continue;

                if (existingDict.TryGetValue(ecode, out var existingRow))
                {
                    existingRow.NEW_DEPARTMENT = row.Cell(2).GetValue<string>()?.Trim();
                    existingRow.NEW_DESIGNATION = row.Cell(3).GetValue<string>()?.Trim();
                    existingRow.POSTED_LOCATION = row.Cell(4).GetValue<string>()?.Trim();
                    existingRow.POSTED_DT = row.Cell(5).GetValue<DateTime>();
                    updatedRows.Add(existingRow);
                }
                else
                {
                    newRows.Add(new EmpRevisedDeptDesgLocDetail
                    {
                        E_CODE = ecode,
                        NEW_DEPARTMENT = row.Cell(2).GetValue<string>()?.Trim(),
                        NEW_DESIGNATION = row.Cell(3).GetValue<string>()?.Trim(),
                        POSTED_LOCATION = row.Cell(4).GetValue<string>()?.Trim(),
                        POSTED_DT = row.Cell(5).GetValue<DateTime>()
                    });
                }
            }

            try
            {
                if (newRows.Any())
                    await _context.EmpRevisedDeptDesgLocDetails.AddRangeAsync(newRows);
                if (updatedRows.Any())
                    _context.EmpRevisedDeptDesgLocDetails.UpdateRange(updatedRows);

                await _context.SaveChangesAsync();
                return BuildFetchSuccessResponse("EmpRevisedDeptDesgLocDetails uploaded successfully", null);
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error uploading EmpRevisedDeptDesgLocDetails");
                return BuildFetchErrorResponse($"Error uploading EmpRevisedDeptDesgLocDetails: {ex.Message}", HttpStatusCode.BadRequest);
            }
        }
        public async Task<FetchAndResponse> GetAllEmpRevisedDeptDesgLocDetailsAsync()
        {
            try
            {
                var data = await _context.EmpRevisedDeptDesgLocDetails.AsNoTracking().ToListAsync();
                if (data == null || data.Count < 1)
                    return BuildFetchErrorResponse("No Data Found", HttpStatusCode.NotFound);
                return BuildFetchSuccessResponse("Fetched all EmpRevisedDeptDesgLocDetails records successfully", data);
            }
            catch (Exception ex)
            {
                return BuildFetchErrorResponse(ex.Message, HttpStatusCode.BadRequest);
            }
        }
        public async Task<FetchAndResponse> UploadPaymentsync(IFormFile file)
        {
            var expectedHeaders = new[] { "E.CODE", "MONTH", "INCENTIVE", "ARREAR", "OVERTIME", "FOODING ALLOWANCE", "MOBILE BILL" };
            if (file == null || file.Length == 0)
                return BuildFetchErrorResponse("No file uploaded", HttpStatusCode.BadRequest);

            using var stream = file.OpenReadStream();
            using var workbook = new XLWorkbook(stream);
            var worksheet = workbook.Worksheet(1);

            // Validate headers
            for (int i = 0; i < expectedHeaders.Length; i++)
            {
                var cellValue = worksheet.Cell(1, i + 1).GetValue<string>().Trim();
                if (!string.Equals(cellValue, expectedHeaders[i], System.StringComparison.OrdinalIgnoreCase))
                    return BuildFetchErrorResponse($"Header mismatch at column {i + 1}: Expected '{expectedHeaders[i]}', found '{cellValue}'", HttpStatusCode.BadRequest);
            }
            if (worksheet.Row(1).CellsUsed().Count() != expectedHeaders.Length)
                return BuildFetchErrorResponse("Header count mismatch", HttpStatusCode.BadRequest);

            var rows = worksheet.RowsUsed().Skip(1).ToList();

            // Helper to format month as MMM-yy
            string FormatMonth(string input)
            {
                if (string.IsNullOrWhiteSpace(input)) return string.Empty;
                input = input.Trim();
                DateTime dt;
                // Try parse as date
                if (DateTime.TryParse(input, out dt))
                {
                    return dt.ToString("MMM-yy").ToUpper();
                }
                // Try parse as MMM-yy or similar
                if (DateTime.TryParseExact(input, new[] { "MMM-yy", "MMM-yyyy", "MM-yyyy", "MM-yy", "yyyy-MM", "yy-MM" }, null, System.Globalization.DateTimeStyles.None, out dt))
                {
                    return dt.ToString("MMM-yy").ToUpper();
                }
                // If already in format, just uppercase
                if (input.Length == 6 && input[3] == '-')
                    return input.ToUpper();
                return input.ToUpper();
            }

            // Check for duplicate (E_CODE, MONTH) in Excel
            var seenKeys = new HashSet<string>(System.StringComparer.OrdinalIgnoreCase);
            foreach (var row in rows)
            {
                var ecode = row.Cell(1).GetValue<string>()?.Trim();
                var monthRaw = row.Cell(2).GetValue<string>()?.Trim();
                var month = FormatMonth(monthRaw);
                var key = $"{ecode}|{month}";
                if (!seenKeys.Add(key))
                    return BuildFetchErrorResponse($"Duplicate combination of E_CODE '{ecode}' and MONTH '{month}' found in Excel.", HttpStatusCode.BadRequest);
            }

            // Upsert logic using (E_CODE, MONTH) as key
            var keys = rows.Select(r => new {
                E_CODE = r.Cell(1).GetValue<string>()?.Trim(),
                MONTH = FormatMonth(r.Cell(2).GetValue<string>()?.Trim())
            }).ToList();

            var ecodes = keys.Select(k => k.E_CODE).Distinct().ToList();
            var months = keys.Select(k => k.MONTH).Distinct().ToList();

            // Fetch all possible matches from DB
            var existing = await _context.tblPayments.AsQueryable()
                .Where(x => ecodes.Contains(x.E_CODE) && months.Contains(x.MONTH))
                .ToListAsync();

            // Build dictionary with composite key
            var existingDict = existing.ToDictionary(x => $"{x.E_CODE}|{x.MONTH}", System.StringComparer.OrdinalIgnoreCase);

            var newRows = new List<tblPayment>();
            var updatedRows = new List<tblPayment>();

            foreach (var row in rows)
            {
                var ecode = row.Cell(1).GetValue<string>()?.Trim();
                var monthRaw = row.Cell(2).GetValue<string>()?.Trim();
                var month = FormatMonth(monthRaw);
                if (string.IsNullOrEmpty(ecode) || string.IsNullOrEmpty(month)) continue;
                var key = $"{ecode}|{month}";

                if (existingDict.TryGetValue(key, out var existingRow))
                {
                    // Update only if cell is not empty
                    if (!string.IsNullOrWhiteSpace(row.Cell(3).GetValue<string>()))
                    existingRow.Incentive = row.Cell(3).GetValue<decimal>();
                    if (!string.IsNullOrWhiteSpace(row.Cell(4).GetValue<string>()))
                    existingRow.ARREAR = row.Cell(4).GetValue<decimal>();
                    if (!string.IsNullOrWhiteSpace(row.Cell(5).GetValue<string>()))
                    existingRow.Overtime = row.Cell(5).GetValue<decimal>();
                    if (!string.IsNullOrWhiteSpace(row.Cell(6).GetValue<string>()))
                    existingRow.Fooding_Allowance = row.Cell(6).GetValue<decimal>();
                    if (!string.IsNullOrWhiteSpace(row.Cell(7).GetValue<string>()))
                    existingRow.Mobile_Bill = row.Cell(7).GetValue<decimal>();
                    existingRow.MONTH = month; // Ensure format
                    updatedRows.Add(existingRow);
                }
                else
                {
                    // Insert: only set value if cell is not empty, else default
                    newRows.Add(new tblPayment
                    {
                        E_CODE = ecode,
                        MONTH = month,
                        Incentive = !string.IsNullOrWhiteSpace(row.Cell(3).GetValue<string>()) ? row.Cell(3).GetValue<decimal>() : default(decimal),
                        ARREAR = !string.IsNullOrWhiteSpace(row.Cell(4).GetValue<string>()) ? row.Cell(4).GetValue<decimal>() : default(decimal),
                        Overtime = !string.IsNullOrWhiteSpace(row.Cell(5).GetValue<string>()) ? row.Cell(5).GetValue<decimal>() : default(decimal),
                        Fooding_Allowance = !string.IsNullOrWhiteSpace(row.Cell(6).GetValue<string>()) ? row.Cell(6).GetValue<decimal>() : default(decimal),
                        Mobile_Bill = !string.IsNullOrWhiteSpace(row.Cell(7).GetValue<string>()) ? row.Cell(7).GetValue<decimal>() : default(decimal)
                    });
                }
            }

            try
            {
                if (newRows.Any())
                    await _context.tblPayments.AddRangeAsync(newRows);
                if (updatedRows.Any())
                    _context.tblPayments.UpdateRange(updatedRows);

                await _context.SaveChangesAsync();
                return BuildFetchSuccessResponse("Payments uploaded successfully", null);
            }
            catch (System.Exception ex)
            {
                _logger.LogError(ex, "Error uploading Payments");
                return BuildFetchErrorResponse($"Error uploading Payments: {ex.Message}", HttpStatusCode.BadRequest);
            }
        }
        public async Task<FetchAndResponse> GetAllPaymentsAsync()
        {
            try
            {
                var data = await _context.tblPayments.AsNoTracking().ToListAsync();
                if (data == null || data.Count < 1)
                    return BuildFetchErrorResponse("No Data Found", HttpStatusCode.NotFound);
                return BuildFetchSuccessResponse("Fetched all Payments records successfully", data);
            }
            catch (System.Exception ex)
            {
                return BuildFetchErrorResponse(ex.Message, HttpStatusCode.BadRequest);
            }
        }
        public async Task<FetchAndResponse> UploadBonusAndGratutityOpeningAsync(IFormFile file)
        {
            var expectedHeaders = new[] { "Ecode", "Month", "Gratuity", "Bonus" };
            if (file == null || file.Length == 0)
                return BuildFetchErrorResponse("No file uploaded", HttpStatusCode.BadRequest);

            using var stream = file.OpenReadStream();
            using var workbook = new XLWorkbook(stream);
            var worksheet = workbook.Worksheet(1);

            // Validate headers
            for (int i = 0; i < expectedHeaders.Length; i++)
            {
                var cellValue = worksheet.Cell(1, i + 1).GetValue<string>().Trim();
                if (!string.Equals(cellValue, expectedHeaders[i], System.StringComparison.OrdinalIgnoreCase))
                    return BuildFetchErrorResponse($"Header mismatch at column {i + 1}: Expected '{expectedHeaders[i]}', found '{cellValue}'", HttpStatusCode.BadRequest);
            }
            if (worksheet.Row(1).CellsUsed().Count() != expectedHeaders.Length)
                return BuildFetchErrorResponse("Header count mismatch", HttpStatusCode.BadRequest);

            var rows = worksheet.RowsUsed().Skip(1).ToList();

            // Check for duplicate (Ecode, Month) in Excel
            var seenKeys = new HashSet<string>(System.StringComparer.OrdinalIgnoreCase);
            foreach (var row in rows)
            {
                var ecode = row.Cell(1).GetValue<string>()?.Trim();
                var month = row.Cell(2).GetValue<string>()?.Trim();
                var key = $"{ecode}|{month}";
                if (!seenKeys.Add(key))
                    return BuildFetchErrorResponse($"Duplicate combination of Ecode '{ecode}' and Month '{month}' found in Excel.", HttpStatusCode.BadRequest);
            }

            var keys = rows.Select(r => new {
                ECode = r.Cell(1).GetValue<string>()?.Trim(),
                Month = r.Cell(2).GetValue<string>()?.Trim()
            }).ToList();

            var ecodes = keys.Select(k => k.ECode).Distinct().ToList();
            var months = keys.Select(k => k.Month).Distinct().ToList();

            // Fetch all possible matches from DB
            var existing = await _context.BonusAndGratutityOpenings.AsQueryable()
                .Where(x => ecodes.Contains(x.ECode) && months.Contains(x.Month))
                .ToListAsync();

            // Build dictionary with composite key
            var existingDict = existing.ToDictionary(x => $"{x.ECode}|{x.Month}", System.StringComparer.OrdinalIgnoreCase);

            var newRows = new List<BonusAndGratutityOpening>();
            var updatedRows = new List<BonusAndGratutityOpening>();

            foreach (var row in rows)
            {
                var ecode = row.Cell(1).GetValue<string>()?.Trim();
                var month = row.Cell(2).GetValue<string>()?.Trim();
                if (string.IsNullOrEmpty(ecode) || string.IsNullOrEmpty(month)) continue;
                var key = $"{ecode}|{month}";

                if (existingDict.TryGetValue(key, out var existingRow))
                {
                    // Update only if cell is not empty
                    if (!string.IsNullOrWhiteSpace(row.Cell(3).GetValue<string>()))
                        existingRow.Gratuity = row.Cell(3).GetValue<decimal>();
                    if (!string.IsNullOrWhiteSpace(row.Cell(4).GetValue<string>()))
                        existingRow.Bonus = row.Cell(4).GetValue<decimal>();
                    updatedRows.Add(existingRow);
                }
                else
                {
                    // Insert: only set value if cell is not empty, else default
                    newRows.Add(new BonusAndGratutityOpening
                    {
                        ECode = ecode,
                        Month = month,
                        Gratuity = !string.IsNullOrWhiteSpace(row.Cell(3).GetValue<string>()) ? row.Cell(3).GetValue<decimal>() : default(decimal),
                        Bonus = !string.IsNullOrWhiteSpace(row.Cell(4).GetValue<string>()) ? row.Cell(4).GetValue<decimal>() : default(decimal)
                    });
                }
            }

            try
            {
                if (newRows.Any())
                    await _context.BonusAndGratutityOpenings.AddRangeAsync(newRows);
                if (updatedRows.Any())
                    _context.BonusAndGratutityOpenings.UpdateRange(updatedRows);

                await _context.SaveChangesAsync();
                return BuildFetchSuccessResponse("BonusAndGratutityOpening uploaded successfully", null);
            }
            catch (System.Exception ex)
            {
                _logger.LogError(ex, "Error uploading BonusAndGratutityOpening");
                return BuildFetchErrorResponse($"Error uploading BonusAndGratutityOpening: {ex.Message}", HttpStatusCode.BadRequest);
            }
        }
        public async Task<FetchAndResponse> UploadEmpSalaryStatusAsync(IFormFile file)
        {
            try
            {
                var expectedHeaders = new[] { "Ecode", "Month", "Status", "ActionDate", "Remarks" };
                if (file == null || file.Length == 0)
                    return BuildFetchErrorResponse("No file uploaded", HttpStatusCode.BadRequest);

                using var stream = file.OpenReadStream();
                using var workbook = new XLWorkbook(stream);
                var worksheet = workbook.Worksheet(1);

                // Validate headers
                for (int i = 0; i < expectedHeaders.Length; i++)
                {
                    var cellValue = worksheet.Cell(1, i + 1).GetValue<string>().Trim();
                    if (!string.Equals(cellValue, expectedHeaders[i], System.StringComparison.OrdinalIgnoreCase))
                        return BuildFetchErrorResponse($"Header mismatch at column {i + 1}: Expected '{expectedHeaders[i]}', found '{cellValue}'", HttpStatusCode.BadRequest);
                }
                if (worksheet.Row(1).CellsUsed().Count() != expectedHeaders.Length)
                    return BuildFetchErrorResponse("Header count mismatch", HttpStatusCode.BadRequest);

                var rows = worksheet.RowsUsed().Skip(1).ToList();

                // Helper to format month as MMM-yy
                string FormatMonth(string input)
                {
                    if (string.IsNullOrWhiteSpace(input)) return string.Empty;
                    input = input.Trim();
                    DateTime dt;
                    // Try parse as date
                    if (DateTime.TryParse(input, out dt))
                    {
                        return dt.ToString("MMM-yy").ToUpper();
                    }
                    // Try parse as MMM-yy or similarLeave
                    if (DateTime.TryParseExact(input, new[] { "MMM-yy", "MMM-yyyy", "MM-yyyy", "MM-yy", "yyyy-MM", "yy-MM" }, null, System.Globalization.DateTimeStyles.None, out dt))
                    {
                        return dt.ToString("MMM-yy").ToUpper();
                    }
                    // If already in format, just uppercase
                    if (input.Length == 6 && input[3] == '-')
                        return input.ToUpper();
                    return input.ToUpper();
                }

                // Check for duplicate (Ecode, Month, ActionDate) in Excel
                var seenKeys = new HashSet<string>(System.StringComparer.OrdinalIgnoreCase);
                foreach (var row in rows)
                {
                    var ecode = row.Cell(1).GetValue<string>()?.Trim();
                    var monthRaw = row.Cell(2).GetValue<string>()?.Trim();
                    var month = FormatMonth(monthRaw);
                    var actionDateStr = row.Cell(4).GetValue<string>()?.Trim();
                    if (string.IsNullOrEmpty(ecode) || string.IsNullOrEmpty(month) || string.IsNullOrWhiteSpace(actionDateStr))
                        return BuildFetchErrorResponse($"Ecode, Month, and ActionDate are required at row {row.RowNumber()}.", HttpStatusCode.BadRequest);
                    if (!DateTime.TryParse(actionDateStr, out var actionDate))
                        return BuildFetchErrorResponse($"Invalid ActionDate '{actionDateStr}' at row {row.RowNumber()}. Use YYYY-MM-DD format.", HttpStatusCode.BadRequest);
                    var key = $"{ecode}|{month}|{actionDate:yyyy-MM-dd}";
                    if (!seenKeys.Add(key))
                        return BuildFetchErrorResponse($"Duplicate combination of Ecode '{ecode}', Month '{month}', and ActionDate '{actionDate:yyyy-MM-dd}' found in Excel.", HttpStatusCode.BadRequest);
                }

                var keys = rows.Select(r =>
                {
                    var ecode = r.Cell(1).GetValue<string>()?.Trim();
                    var month = FormatMonth(r.Cell(2).GetValue<string>()?.Trim());
                    var actionDateStr = r.Cell(4).GetValue<string>()?.Trim();
                    DateTime? actionDate = null;
                    if (!string.IsNullOrWhiteSpace(actionDateStr) && DateTime.TryParse(actionDateStr, out var parsedDate))
                        actionDate = parsedDate;
                    return new { Ecode = ecode, Month = month, ActionDate = actionDate };
                }).ToList();

                var ecodes = keys.Select(k => k.Ecode).Distinct().ToList();
                var months = keys.Select(k => k.Month).Distinct().ToList();
                var actionDates = keys.Where(k => k.ActionDate.HasValue).Select(k => k.ActionDate.Value.Date).Distinct().ToList();

                // Fetch all possible matches from DB
                var existing = await _context.EmpSalaryStatuses
    .Where(x => ecodes.Contains(x.ECode)
             && months.Contains(x.Month)
             && x.ActionDate.HasValue
             && actionDates.Contains(x.ActionDate.Value.Date))
    .ToListAsync();


                // Build dictionary with composite key
                var existingDict = existing.ToDictionary(x => $"{x.ECode}|{x.Month}|{x.ActionDate:yyyy-MM-dd}", System.StringComparer.OrdinalIgnoreCase);

                var newRows = new List<EmpSalaryStatus>();
                var updatedRows = new List<EmpSalaryStatus>();

                foreach (var row in rows)
                {
                    var ecode = row.Cell(1).GetValue<string>()?.Trim();
                    var monthRaw = row.Cell(2).GetValue<string>()?.Trim();
                    var month = FormatMonth(monthRaw);
                    var statusValue = row.Cell(3).GetValue<string>()?.Trim();
                    var actionDateStr = row.Cell(4).GetValue<string>()?.Trim();
                    var remarks = row.Cell(5).GetValue<string>()?.Trim();
                    if (string.IsNullOrEmpty(ecode) || string.IsNullOrEmpty(month) || string.IsNullOrWhiteSpace(actionDateStr)) continue;
                    if (!DateTime.TryParse(actionDateStr, out var actionDate))
                        return BuildFetchErrorResponse($"Invalid ActionDate '{actionDateStr}' at row {row.RowNumber()}. Use YYYY-MM-DD format.", HttpStatusCode.BadRequest);
                    var key = $"{ecode}|{month}|{actionDate:yyyy-MM-dd}";

                    // Validate status value if present
                    if (!string.IsNullOrWhiteSpace(statusValue))
                    {
                        var statusLower = statusValue.Trim().ToLower();
                        if (statusLower != "hold" && statusLower != "released")
                        {
                            return BuildFetchErrorResponse($"Invalid Status value '{statusValue}' at row {row.RowNumber()}. Only 'hold' or 'released' are allowed.", HttpStatusCode.BadRequest);
                        }
                    }

                    if (existingDict.TryGetValue(key, out var existingRow))
                    {
                        // Update only if cell is not empty
                        if (!string.IsNullOrWhiteSpace(statusValue))
                            existingRow.Status = statusValue;
                        existingRow.ActionDate = actionDate;
                        // Remarks is optional, always update (can be empty)
                        existingRow.Remarks = remarks;
                        updatedRows.Add(existingRow);
                    }
                    else
                    {
                        // Insert: only set value if cell is not empty, else default
                        newRows.Add(new EmpSalaryStatus
                        {
                            ECode = ecode,
                            Month = month,
                            Status = !string.IsNullOrWhiteSpace(statusValue) ? statusValue : null,
                            ActionDate = actionDate,
                            Remarks = remarks
                        });
                    }
                }

                try
                {
                    if (newRows.Any())
                        await _context.EmpSalaryStatuses.AddRangeAsync(newRows);
                    if (updatedRows.Any())
                        _context.EmpSalaryStatuses.UpdateRange(updatedRows);

                    await _context.SaveChangesAsync();
                    return BuildFetchSuccessResponse("EmpSalaryStatus uploaded successfully", null);
                }
                catch (System.Exception ex)
                {
                    _logger.LogError(ex, "Error uploading EmpSalaryStatus");
                    return BuildFetchErrorResponse($"Error uploading EmpSalaryStatus: {ex.Message}", HttpStatusCode.BadRequest);
                }
            }
            catch (Exception ex) {
                return BuildFetchErrorResponse($"Error uploading EmpSalaryStatus: {ex.Message}", HttpStatusCode.BadRequest);
            }
        }
        public async Task<FetchAndResponse> GetBonusAndGratutityOpeningByEcodeAsync(string? ecode)
        {
            try
            {
                var query = _context.BonusAndGratutityOpenings.AsNoTracking().AsQueryable();
                if (!string.IsNullOrWhiteSpace(ecode))
                    query = query.Where(x => x.ECode == ecode);
                var data = await query.ToListAsync();
                if (data == null || data.Count < 1)
                    return BuildFetchErrorResponse("No Data Found", HttpStatusCode.NotFound);
                return BuildFetchSuccessResponse("Fetched BonusAndGratutityOpening records successfully", data);
            }
            catch (System.Exception ex)
            {
                return BuildFetchErrorResponse(ex.Message, HttpStatusCode.BadRequest);
            }
        }
        public async Task<FetchAndResponse> GetEmpSalaryStatusByEcodeAsync(string? ecode)
        {
            try
            {
                var query = _context.EmpSalaryStatuses.AsNoTracking().AsQueryable();
                if (!string.IsNullOrWhiteSpace(ecode))
                    query = query.Where(x => x.ECode == ecode);
                var data = await query.ToListAsync();
                if (data == null || data.Count < 1)
                    return BuildFetchErrorResponse("No Data Found", HttpStatusCode.NotFound);
                return BuildFetchSuccessResponse("Fetched EmpSalaryStatus records successfully", data);
            }
            catch (System.Exception ex)
            {
                return BuildFetchErrorResponse(ex.Message, HttpStatusCode.BadRequest);
            }
        }
        public async Task<(bool Success, string Message)> UploadCompOffDataAsync(IFormFile file, string createdBy)
        {
            try
            {
                if (file == null || file.Length == 0)
                {
                    _logger.LogWarning("No file uploaded in CompOff data upload.");
                    return (false, "No file uploaded");
                }

                using (var stream = file.OpenReadStream())
                {
                    using (var workbook = new XLWorkbook(stream))
                    {
                        var worksheet = workbook.Worksheet(1); // Get first worksheet
                        var rows = worksheet.RowsUsed().Skip(1); // Skip header row

                        foreach (var row in rows)
                        {
                            // Handle string columns with "NA" default
                            var ecode = row.Cell(1).GetValue<string>()?.Trim() ?? "NA";
                            var monthYearStr = row.Cell(2).GetValue<string>()?.Trim() ?? "NA";
                            var compOffEarn = row.Cell(3).IsEmpty() ? 0.0m : row.Cell(3).GetValue<decimal>();

                            // Parse MonthYear to DateTime? (nullable)
                            DateTime? monthYear = null;
                            if (!string.IsNullOrWhiteSpace(monthYearStr) && monthYearStr != "NA" && DateTime.TryParse(monthYearStr, out var parsedMonthYear))
                            {
                                monthYear = parsedMonthYear;
                            }

                            // Check if record exists for Ecode and MonthYear
                            var existingRecord = await _context.tblCompOffs
                                .FirstOrDefaultAsync(p => p.Ecode == ecode && p.MonthYear == monthYear);

                            if (existingRecord != null)
                            {
                                // Update existing record
                                existingRecord.CompOffEarn = compOffEarn;
                                existingRecord.CreatedBy = createdBy;
                                existingRecord.CreatedOn = DateTime.UtcNow;
                                _logger.LogInformation("Updated CompOff record for Ecode: {Ecode}, MonthYear: {MonthYear}", ecode, monthYear);
                            }
                            else
                            {
                                // Create new comp off record
                                var compOffRecord = new tblCompOff
                                {
                                    Ecode = ecode,
                                    MonthYear = monthYear,
                                    CompOffEarn = compOffEarn,
                                    CreatedBy = createdBy,
                                    CreatedOn = DateTime.UtcNow
                                };
                                _context.tblCompOffs.Add(compOffRecord);
                                _logger.LogInformation("Created new CompOff record for Ecode: {Ecode}, MonthYear: {MonthYear}", ecode, monthYear);
                            }
                        }

                        await _context.SaveChangesAsync();
                        _logger.LogInformation("CompOff data uploaded successfully, processed {RowCount} rows.", rows.Count());
                        return (true, "Comp off data uploaded successfully");
                    }
                }
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error uploading comp off data.");
                return (false, $"Error uploading comp off data: {ex.Message}");
            }
        }
        public async Task<List<CompOffDto>> GetCompOffListAsync()
        {
            try
            {
                var compOffList = await _context.tblCompOffs
                    .AsNoTracking()
                    .OrderBy(c => c.MonthYear)
                    .ThenBy(c => c.Ecode)
                    .Select(c => new CompOffDto
                    {
                        CompOffId = c.CompOffId,
                        Ecode = c.Ecode,
                        MonthYear = c.MonthYear != null ? c.MonthYear.Value.ToString("MMM-yy") : null,
                        CompOffEarn = c.CompOffEarn,
                        CreatedBy = c.CreatedBy,
                        CreatedOn = (DateTime)c.CreatedOn
                    })
                    .ToListAsync();
                return compOffList;
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error retrieving CompOff list.");
                throw;
            }
        }
        public async Task<FetchAndResponse> UploadStoreStateLinkingAsync(IFormFile file)
        {
            var expectedHeaders = new[] { "ST_CD", "State" };
            if (file == null || file.Length == 0)
                return BuildFetchErrorResponse("No file uploaded", HttpStatusCode.BadRequest);

            using var stream = file.OpenReadStream();
            using var workbook = new XLWorkbook(stream);
            var worksheet = workbook.Worksheet(1);

            // Validate headers
            for (int i = 0; i < expectedHeaders.Length; i++)
            {
                var cellValue = worksheet.Cell(1, i + 1).GetValue<string>().Trim();
                if (!string.Equals(cellValue, expectedHeaders[i], System.StringComparison.OrdinalIgnoreCase))
                    return BuildFetchErrorResponse($"Header mismatch at column {i + 1}: Expected '{expectedHeaders[i]}', found '{cellValue}'", HttpStatusCode.BadRequest);
            }
            if (worksheet.Row(1).CellsUsed().Count() != expectedHeaders.Length)
                return BuildFetchErrorResponse("Header count mismatch", HttpStatusCode.BadRequest);

            var rows = worksheet.RowsUsed().Skip(1).ToList();

            // Check for duplicate ST_CD in Excel
            var seenStCds = new HashSet<string>(System.StringComparer.OrdinalIgnoreCase);
            foreach (var row in rows)
            {
                var stCd = row.Cell(1).GetValue<string>()?.Trim();
                if (string.IsNullOrWhiteSpace(stCd))
                    return BuildFetchErrorResponse($"ST_CD cannot be blank at row {row.RowNumber()}", HttpStatusCode.BadRequest);
                
                if (!seenStCds.Add(stCd))
                    return BuildFetchErrorResponse($"Duplicate ST_CD '{stCd}' found in Excel at row {row.RowNumber()}", HttpStatusCode.BadRequest);
            }

            // Get all ST_CDs and States from Excel
            var stCds = rows.Select(r => r.Cell(1).GetValue<string>()?.Trim()).ToList();
            var states = rows.Select(r => r.Cell(2).GetValue<string>()?.Trim()).Where(s => !string.IsNullOrWhiteSpace(s)).Distinct().ToList();

            // Validate that all States exist in either PTPolicyMaster or LWFPolicyMaster
            var validStates = await _context.PTPolicyMasters
                .Select(p => p.State)
                .Union(_context.LWFPolicyMasters.Select(l => l.State))
                .ToListAsync();

            var invalidStates = states.Where(s => !validStates.Any(vs => string.Equals(vs, s, StringComparison.OrdinalIgnoreCase))).ToList();
            if (invalidStates.Any())
            {
                return BuildFetchErrorResponse($"The following States have no LWF or PT Tax policy defined: {string.Join(", ", invalidStates)}", HttpStatusCode.BadRequest);
            }

            // Fetch existing records from DB
            var existing = await _context.StoreStateLinkings.AsQueryable()
                .Where(x => stCds.Contains(x.ST_CD))
                .ToListAsync();
            var existingDict = existing.ToDictionary(x => x.ST_CD, System.StringComparer.OrdinalIgnoreCase);

            var newRows = new List<StoreStateLinking>();
            var updatedRows = new List<StoreStateLinking>();

            foreach (var row in rows)
            {
                var stCd = row.Cell(1).GetValue<string>()?.Trim();
                var state = row.Cell(2).GetValue<string>()?.Trim();
                
                if (string.IsNullOrWhiteSpace(stCd))
                    continue; // Skip if ST_CD is empty (shouldn't happen due to validation above)

                if (existingDict.TryGetValue(stCd, out var existingRow))
                {
                    // Update existing record
                    existingRow.State = state;
                    updatedRows.Add(existingRow);
                }
                else
                {
                    // Create new record
                    newRows.Add(new StoreStateLinking
                    {
                        ST_CD = stCd,
                        State = state
                    });
                }
            }

            try
            {
                if (newRows.Any())
                    await _context.StoreStateLinkings.AddRangeAsync(newRows);
                if (updatedRows.Any())
                    _context.StoreStateLinkings.UpdateRange(updatedRows);

                await _context.SaveChangesAsync();
                return BuildFetchSuccessResponse("StoreStateLinking uploaded successfully", null);
            }
            catch (System.Exception ex)
            {
                _logger.LogError(ex, "Error uploading StoreStateLinking");
                return BuildFetchErrorResponse($"Error uploading StoreStateLinking: {ex.Message}", HttpStatusCode.BadRequest);
            }
        }
        public async Task<FetchAndResponse> GetAllStoreStateLinkingAsync()
        {
            try
            {
                var data = await _context.StoreStateLinkings.AsNoTracking().ToListAsync();
                if (data == null || data.Count < 1)
                    return BuildFetchErrorResponse("No Data Found", HttpStatusCode.NotFound);
                return BuildFetchSuccessResponse("Fetched all StoreStateLinking records successfully", data);
            }
            catch (System.Exception ex)
            {
                return BuildFetchErrorResponse(ex.Message, HttpStatusCode.BadRequest);
            }
        }

        public async Task<FetchAndResponse> GetStoreWhichCanAddAsync()
        {
            try
            {
                var data = await _context.vw_StoreWhichCanAdds
                    .AsNoTracking()
                    .ToListAsync();
                if (data == null || data.Count < 1)
                    return BuildFetchErrorResponse("No Data Found", HttpStatusCode.NotFound);
                return BuildFetchSuccessResponse("Fetched StoreWhichCanAdd successfully", data);
            }
            catch (System.Exception ex)
            {
                return BuildFetchErrorResponse(ex.Message, HttpStatusCode.BadRequest);
            }
        }

        public async Task<(bool Success, string Message, byte[] FileBytes, string ContentType, string FileName)> GetStoreWhichCanAddExcelAsync()
        {
            try
            {
                var data = await _context.vw_StoreWhichCanAdds
                    .AsNoTracking()
                    .ToListAsync();

                if (data == null || data.Count < 1)
                {
                    return (false, "No Data Found", null, null, null);
                }

                using var wb = new XLWorkbook();
                var ws = wb.AddWorksheet("Stores");

                // Header
                ws.Cell(1, 1).Value = "State";
                ws.Cell(1, 1).Style.Font.SetBold();

                // Rows
                var rowIndex = 2;
                foreach (var row in data)
                {
                    ws.Cell(rowIndex, 1).Value = row.State;
                    rowIndex++;
                }

                // Auto fit
                ws.Columns().AdjustToContents();

                using var ms = new MemoryStream();
                wb.SaveAs(ms);
                var bytes = ms.ToArray();
                return (true, "Excel generated", bytes, "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet", $"StoreWhichCanAdd_{DateTime.UtcNow:yyyyMMdd_HHmmss}.xlsx");
            }
            catch (System.Exception ex)
            {
                _logger.LogError(ex, "Error generating StoreWhichCanAdd Excel");
                return (false, ex.Message, null, null, null);
            }
        }
    }
}
public class CompOffDto
{
    public int CompOffId { get; set; }
    public string Ecode { get; set; }
    public string MonthYear { get; set; }
    public decimal CompOffEarn { get; set; }
    public string CreatedBy { get; set; }
    public DateTime CreatedOn { get; set; }
} 