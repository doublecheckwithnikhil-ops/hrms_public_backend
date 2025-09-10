using ClosedXML.Excel;
using HRMSAPI.Data;
using HRMSAPI.Interfaces;
using Roomsy.DTOS.GenericsResponses;
using System.Net;
using System.Collections.Generic;
using Microsoft.EntityFrameworkCore;

namespace HRMSAPI.Implementation
{
    public class BgtSeatMasterService : BaseService, IBgtSeatMasterService
    {
        private readonly IConfiguration _configuration;
        private readonly HRMSContext _context;
        private readonly ILogger<BgtSeatMasterService> _logger;

        public BgtSeatMasterService(HRMSContext context, IConfiguration configuration, ILogger<BgtSeatMasterService> logger) : base(context)
        {
            _configuration = configuration;
            _context = context;
            _logger = logger;
        }

        public async Task<FetchAndResponse> UploadBgtSeatMasterExcelAsync(IFormFile file)
        {
            var expectedHeaders = new[] { "LOC CODE", "DEPT S.NO.", "DEPARTMENT", "DESG S.NO.", "DESIGNATION", "SEAT MASTER NO.", "SALARY BGT", "ORG CHART", "REPORTING MANAGER DESG", "ACTIVE" };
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

            var rows = worksheet.RowsUsed().Skip(1).ToList();

            // Check for duplicate SEAT_MASTER_NO in Excel
            var seenSeatMasterNos = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var row in rows)
            {
                var seatMasterNo = row.Cell(6).GetValue<string>()?.Trim();
                if (!string.IsNullOrEmpty(seatMasterNo))
                {
                    if (!seenSeatMasterNos.Add(seatMasterNo))
                        return BuildFetchErrorResponse($"Duplicate SEAT MASTER NO. '{seatMasterNo}' found in Excel.", HttpStatusCode.BadRequest);
                }
            }

            // Fetch all existing SEAT_MASTER_NO for fast lookup
            var seatMasterNos = rows.Select(r => r.Cell(6).GetValue<string>()?.Trim()).Where(s => !string.IsNullOrEmpty(s)).ToList();
            var existing = await _context.BGTSEATMasters
                .Where(x => seatMasterNos.Contains(x.SEAT_MASTER_NO))
                .ToListAsync();

            var existingDict = existing.ToDictionary(x => x.SEAT_MASTER_NO, StringComparer.OrdinalIgnoreCase);

            var newRows = new List<BGTSEATMaster>();
            var updatedRows = new List<BGTSEATMaster>();

            foreach (var row in rows)
            {
                var seatMasterNo = row.Cell(6).GetValue<string>()?.Trim();
                if (string.IsNullOrEmpty(seatMasterNo))
                    continue; // skip rows with no seat master no

                var activeStr = row.Cell(10).GetValue<string>()?.Trim();
                bool isActive = activeStr?.Trim().ToLower() == "yes";

                if (existingDict.TryGetValue(seatMasterNo, out var existingRow))
                {
                    // Update existing
                    existingRow.LOC_CODE = row.Cell(1).GetValue<string>()?.Trim();
                    existingRow.DEPT_SNO = row.Cell(2).GetValue<string>()?.Trim();
                    existingRow.DEPARTMENT = row.Cell(3).GetValue<string>()?.Trim();
                    existingRow.DESG_SNO = row.Cell(4).GetValue<string>()?.Trim();
                    existingRow.DESIGNATION = row.Cell(5).GetValue<string>()?.Trim();
                    existingRow.SALARY_BGT = decimal.TryParse(row.Cell(7).GetValue<string>(), out var sal) ? sal : (decimal?)null;
                    existingRow.ORG_CHART = row.Cell(8).GetValue<string>()?.Trim();
                    existingRow.REPORTING_MANAGER = row.Cell(9).GetValue<string>()?.Trim();
                    existingRow.ACTIVE = isActive;
                    updatedRows.Add(existingRow);
                }
                else
                {
                    // Insert new
                    newRows.Add(new BGTSEATMaster
                    {
                        LOC_CODE = row.Cell(1).GetValue<string>()?.Trim(),
                        DEPT_SNO = row.Cell(2).GetValue<string>()?.Trim(),
                        DEPARTMENT = row.Cell(3).GetValue<string>()?.Trim(),
                        DESG_SNO = row.Cell(4).GetValue<string>()?.Trim(),
                        DESIGNATION = row.Cell(5).GetValue<string>()?.Trim(),
                        SEAT_MASTER_NO = seatMasterNo,
                        SALARY_BGT = decimal.TryParse(row.Cell(7).GetValue<string>(), out var sal) ? sal : (decimal?)null,
                        ORG_CHART = row.Cell(8).GetValue<string>()?.Trim(),
                        REPORTING_MANAGER = row.Cell(9).GetValue<string>()?.Trim(),
                        ACTIVE = isActive
                    });
                }
            }

            using var transaction = await _context.Database.BeginTransactionAsync();
            try
            {
                if (newRows.Any())
                    await _context.BGTSEATMasters.AddRangeAsync(newRows);
                if (updatedRows.Any())
                    _context.BGTSEATMasters.UpdateRange(updatedRows);

                await _context.SaveChangesAsync();
                await transaction.CommitAsync();
                return BuildFetchSuccessResponse("BGTSEATMaster uploaded successfully", null);
            }
            catch (Exception ex)
            {
                await transaction.RollbackAsync();
                return BuildFetchErrorResponse($"Error uploading BGTSEATMaster: {ex.Message}", HttpStatusCode.BadRequest);
            }
        }

        public async Task<FetchAndResponse> GetAllBgtSeatMasterAsync()
        {
            try
            {
                var data = await _context.BGTSEATMasters.ToListAsync();
                if (data == null || data.Count<1) {
                    return BuildFetchErrorResponse("No Data Found",HttpStatusCode.NotFound);
                }
                return BuildFetchSuccessResponse("Fetched all BGTSEATMaster records successfully", data);
            }
            catch (Exception ex) {
                return BuildFetchErrorResponse(ex.Message,HttpStatusCode.BadRequest);
            }
        }
    }
}
