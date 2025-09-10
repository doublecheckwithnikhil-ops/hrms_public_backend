using HRMSAPI.Data;
using HRMSAPI.DTO;
using HRMSAPI.Interfaces;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using ClosedXML.Excel;
using Microsoft.Data.SqlClient;
using System.Data;
using System.Data.Common;

namespace HRMSAPI.Implementation
{
    public class PayrollRepository : IPayrollService
    {
        private readonly HRMSContext _context;

        public PayrollRepository(HRMSContext context)
        {
            _context = context;
        }

        public async Task<(List<EmployeePayrollDTO> Records, int TotalRecords)> GetPayrollRecordsAsync(
      string? searchTerm = null,
      string? ecode = null,
      long? employeeId = null,
      string? location = null,
      int page = 1,
      int pageSize = 10,
      bool fetchAll = false)
        {
            try
            {
                // Ensure page and pageSize are valid when not fetching all
                if (!fetchAll)
                {
                    page = Math.Max(1, page);
                    pageSize = Math.Max(1, pageSize);
                }

                // Build query with left join to handle cases where Location may not match
                var query = from ep in _context.EmployeePayrolls.AsNoTracking()
                            join loc in _context.tblLocations.AsNoTracking()
                                on ep.Location equals loc.LocationId.ToString() into locations
                            from loc in locations.DefaultIfEmpty()
                            select new EmployeePayrollDTO
                            {
                                EmployeePayRollId = ep.EmployeePayRollId,
                                Location = loc != null ? loc.STCode : null,
                                Ecode = ep.Ecode,
                                BGT_Salary = ep.BGT_Salary ?? 0m,
                                Payable_Days = ep.Payable_Days ?? 0m,
                                Gross_Salary = ep.Gross_Salary ?? 0m,
                                Total_Deduction = ep.Total_Deduction ?? 0m,
                                Payable_Salary = ep.Payable_Salary ?? 0m,
                                PF = ep.PF ?? 0m,
                                ESI = ep.ESI ?? 0m,
                                TDS = ep.TDS ?? 0m,
                                P_TAX = ep.P_TAX ?? 0m,
                                CASH_SHORT = ep.CASH_SHORT ?? 0m,
                                DIESEL = ep.DIESEL ?? 0m,
                                PENALTY = ep.PENALTY ?? 0m,
                                LOAN = ep.LOAN ?? 0m,
                                OT_AMT = ep.OT_AMT ?? 0m,
                                INCENTIVE_AMT = ep.INCENTIVE_AMT ?? 0m,
                                FOODING_ALL = ep.FOODING_ALL ?? 0m,
                                ARRERS = ep.ARRERS ?? 0m,
                                EXTRA_DAYS_ALLOWANCE = ep.EXTRA_DAYS_ALLOWANCE ?? 0m,
                                CretedOn = ep.CretedOn ?? DateTime.MinValue,
                                CreatedBy = ep.CreatedBy,
                                LastUpdatedBy = ep.LastUpdatedBy,
                                LastUpdatedOn = ep.LastUpdatedOn,
                                EmployeeId = ep.EmployeeId,
                                FullName = ep.Employee != null ? ep.Employee.FULL_NAME : null,
                                EmailAddress = ep.Employee != null ? ep.Employee.EMAIL_ADDRESS : null,
                                MonthYear = ep.MonthYear
                            };

                // Apply search across all columns
                if (!string.IsNullOrWhiteSpace(searchTerm))
                {
                    searchTerm = searchTerm.Trim().ToLower();
                    query = query.Where(ep =>
                        (ep.Ecode != null && ep.Ecode.ToLower().Contains(searchTerm)) ||
                        (ep.Location != null && ep.Location.ToLower().Contains(searchTerm)) ||
                        (ep.FullName != null && ep.FullName.ToLower().Contains(searchTerm)) ||
                        (ep.EmailAddress != null && ep.EmailAddress.ToLower().Contains(searchTerm)) ||
                        ep.BGT_Salary.ToString().Contains(searchTerm) ||
                        ep.Payable_Days.ToString().Contains(searchTerm) ||
                        ep.Gross_Salary.ToString().Contains(searchTerm) ||
                        ep.Total_Deduction.ToString().Contains(searchTerm) ||
                        ep.Payable_Salary.ToString().Contains(searchTerm) ||
                        ep.PF.ToString().Contains(searchTerm) ||
                        ep.ESI.ToString().Contains(searchTerm) ||
                        ep.TDS.ToString().Contains(searchTerm) ||
                        ep.P_TAX.ToString().Contains(searchTerm) ||
                        ep.CASH_SHORT.ToString().Contains(searchTerm) ||
                        ep.DIESEL.ToString().Contains(searchTerm) ||
                        ep.PENALTY.ToString().Contains(searchTerm) ||
                        ep.LOAN.ToString().Contains(searchTerm) ||
                        ep.OT_AMT.ToString().Contains(searchTerm) ||
                        ep.INCENTIVE_AMT.ToString().Contains(searchTerm) ||
                        ep.FOODING_ALL.ToString().Contains(searchTerm) ||
                        ep.ARRERS.ToString().Contains(searchTerm) ||
                        ep.EXTRA_DAYS_ALLOWANCE.ToString().Contains(searchTerm) ||
                        ep.CretedOn.ToString().Contains(searchTerm) ||
                        (ep.CreatedBy != null && ep.CreatedBy.ToLower().Contains(searchTerm)) ||
                        (ep.LastUpdatedBy != null && ep.LastUpdatedBy.ToLower().Contains(searchTerm)) ||
                        (ep.LastUpdatedOn != null && ep.LastUpdatedOn.ToString().Contains(searchTerm)));
                }

                // Apply specific filters
                if (!string.IsNullOrWhiteSpace(ecode))
                {
                    query = query.Where(ep => ep.Ecode != null && ep.Ecode.Contains(ecode, StringComparison.OrdinalIgnoreCase));
                }
                if (employeeId.HasValue)
                {
                    query = query.Where(ep => ep.EmployeeId == employeeId.Value);
                }
                if (!string.IsNullOrWhiteSpace(location))
                {
                    query = query.Where(ep => ep.Location != null && ep.Location.Contains(location, StringComparison.OrdinalIgnoreCase));
                }

                // Get total records
                var totalRecords = await query.CountAsync();

                // Apply pagination only if fetchAll is false
                if (!fetchAll)
                {
                    query = query
                        .Skip((page - 1) * pageSize)
                        .Take(pageSize);
                }

                // Fetch records
                var records = await query
                    .OrderByDescending(ep => ep.CretedOn)
                    .ToListAsync();

                return (records, totalRecords);
            }
            catch (Exception ex)
            {
                Console.WriteLine($"Error retrieving payroll records: {ex.Message}");
                return (new List<EmployeePayrollDTO>(), 0);
            }
        }
        public async Task<(bool Success, string Message)> UploadPayrollDataAsync(IFormFile file, string createdBy)
        {
            try
            {
                if (file == null || file.Length == 0)
                    return (false, "No file uploaded");

                using (var stream = file.OpenReadStream())
                {
                    using (var workbook = new XLWorkbook(stream))
                    {
                        var worksheet = workbook.Worksheet(1); // Get first worksheet
                        var rows = worksheet.RowsUsed().Skip(1); // Skip header row

                        foreach (var row in rows)
                        {
                            // Handle string columns with "NA" default
                            var locationStoreName = row.Cell(1).GetValue<string>()?.Trim() ?? "NA";
                            var ecode = row.Cell(2).GetValue<string>()?.Trim() ?? "NA";
                            var monthYearStr = row.Cell(3).GetValue<string>()?.Trim() ?? "NA";

                            // Handle decimal columns with 0.0 default
                            var bgtSalary = row.Cell(4).IsEmpty() ? 0.0m : row.Cell(4).GetValue<decimal>();
                            var payableDays = row.Cell(5).IsEmpty() ? 0.0m : row.Cell(5).GetValue<decimal>();
                            var otAmt = row.Cell(6).IsEmpty() ? 0.0m : row.Cell(6).GetValue<decimal>();
                            var incentiveAmt = row.Cell(7).IsEmpty() ? 0.0m : row.Cell(7).GetValue<decimal>();
                            var foodingAll = row.Cell(8).IsEmpty() ? 0.0m : row.Cell(8).GetValue<decimal>();
                            var arrers = row.Cell(9).IsEmpty() ? 0.0m : row.Cell(9).GetValue<decimal>();
                            var extraDaysAllowance = row.Cell(10).IsEmpty() ? 0.0m : row.Cell(10).GetValue<decimal>();
                            var grossSalary = row.Cell(11).IsEmpty() ? 0.0m : row.Cell(11).GetValue<decimal>();
                            var pf = row.Cell(12).IsEmpty() ? 0.0m : row.Cell(12).GetValue<decimal>();
                            var esi = row.Cell(13).IsEmpty() ? 0.0m : row.Cell(13).GetValue<decimal>();
                            var tds = row.Cell(14).IsEmpty() ? 0.0m : row.Cell(14).GetValue<decimal>();
                            var pTax = row.Cell(15).IsEmpty() ? 0.0m : row.Cell(15).GetValue<decimal>();
                            var cashShort = row.Cell(16).IsEmpty() ? 0.0m : row.Cell(16).GetValue<decimal>();
                            var diesel = row.Cell(17).IsEmpty() ? 0.0m : row.Cell(17).GetValue<decimal>();
                            var penalty = row.Cell(18).IsEmpty() ? 0.0m : row.Cell(18).GetValue<decimal>();
                            var loan = row.Cell(19).IsEmpty() ? 0.0m : row.Cell(19).GetValue<decimal>();
                            var totalDeduction = row.Cell(20).IsEmpty() ? 0.0m : row.Cell(20).GetValue<decimal>();
                            var payableSalary = row.Cell(21).IsEmpty() ? 0.0m : row.Cell(21).GetValue<decimal>();

                            // Parse MonthYear to DateTime? (nullable)
                            DateTime? monthYear = null;
                            if (!string.IsNullOrWhiteSpace(monthYearStr) && monthYearStr != "NA" && DateTime.TryParse(monthYearStr, out var parsedMonthYear))
                            {
                                monthYear = parsedMonthYear;
                            }

                            // Get LocationId from LocationStoreName
                            var location = await _context.tblLocations.AsNoTracking().AsQueryable()
                                .FirstOrDefaultAsync(l => l.STCode == locationStoreName);

                            if (location == null)
                            {
                                return (false, $"Location not found: {locationStoreName}");
                            }

                            // Check if record exists for the Ecode
                            var existingRecord = await _context.EmployeePayrolls
                                .FirstOrDefaultAsync(p => p.Ecode == ecode);

                            if (existingRecord != null)
                            {
                                // Update existing record
                                existingRecord.Location = location.LocationId.ToString();
                                existingRecord.MonthYear = monthYear;
                                existingRecord.BGT_Salary = bgtSalary;
                                existingRecord.Payable_Days = payableDays;
                                existingRecord.OT_AMT = otAmt;
                                existingRecord.INCENTIVE_AMT = incentiveAmt;
                                existingRecord.FOODING_ALL = foodingAll;
                                existingRecord.ARRERS = arrers;
                                existingRecord.EXTRA_DAYS_ALLOWANCE = extraDaysAllowance;
                                existingRecord.Gross_Salary = grossSalary;
                                existingRecord.PF = pf;
                                existingRecord.ESI = esi;
                                existingRecord.TDS = tds;
                                existingRecord.P_TAX = pTax;
                                existingRecord.CASH_SHORT = cashShort;
                                existingRecord.DIESEL = diesel;
                                existingRecord.PENALTY = penalty;
                                existingRecord.LOAN = loan;
                                existingRecord.Total_Deduction = totalDeduction;
                                existingRecord.Payable_Salary = payableSalary;
                                existingRecord.CretedOn = DateTime.UtcNow;
                                existingRecord.CreatedBy = createdBy;
                            }
                            else
                            {
                                // Create new payroll record
                                var payrollRecord = new EmployeePayroll
                                {
                                    Location = location.LocationId.ToString(),
                                    Ecode = ecode,
                                    MonthYear = monthYear,
                                    BGT_Salary = bgtSalary,
                                    Payable_Days = payableDays,
                                    OT_AMT = otAmt,
                                    INCENTIVE_AMT = incentiveAmt,
                                    FOODING_ALL = foodingAll,
                                    ARRERS = arrers,
                                    EXTRA_DAYS_ALLOWANCE = extraDaysAllowance,
                                    Gross_Salary = grossSalary,
                                    PF = pf,
                                    ESI = esi,
                                    TDS = tds,
                                    P_TAX = pTax,
                                    CASH_SHORT = cashShort,
                                    DIESEL = diesel,
                                    PENALTY = penalty,
                                    LOAN = loan,
                                    Total_Deduction = totalDeduction,
                                    Payable_Salary = payableSalary,
                                    CretedOn = DateTime.UtcNow,
                                    CreatedBy = createdBy
                                };
                                _context.EmployeePayrolls.Add(payrollRecord);
                            }
                        }

                        await _context.SaveChangesAsync();
                        return (true, "Payroll data uploaded successfully");
                    }
                }
            }
            catch (Exception ex)
            {
                return (false, $"Error uploading payroll data: {ex.Message}");
            }
        }

        public async Task<PayrollSummaryResponseDto> GetPayrollSummaryAsync(DateTime startDate, DateTime endDate, int pageNumber, int pageSize)
        {
            if (pageNumber < 1) pageNumber = 1;
            if (pageSize < 1) pageSize = 10;
            if (pageSize > 100) pageSize = 100; // Prevent excessive data retrieval

            var payrollRecords = new List<PayRollSummaryDto>();
            var totals = new TotalSummary();

            try
            {
                using var connection = _context.Database.GetDbConnection();
                using var command = connection.CreateCommand();
                command.CommandText = "sp_GetPayrollSummary";
                command.CommandType = CommandType.StoredProcedure;

                command.Parameters.Add(new SqlParameter("@StartDate", SqlDbType.Date) { Value = startDate });
                command.Parameters.Add(new SqlParameter("@EndDate", SqlDbType.Date) { Value = endDate });
                command.Parameters.Add(new SqlParameter("@PageNumber", SqlDbType.Int) { Value = pageNumber });
                command.Parameters.Add(new SqlParameter("@PageSize", SqlDbType.Int) { Value = pageSize });

                await connection.OpenAsync();
                using var reader = await command.ExecuteReaderAsync();

                // Read payroll records
                while (await reader.ReadAsync())
                {
                    payrollRecords.Add(new PayRollSummaryDto
                    {
                        LocationName = reader["LocationName"] as string,
                        STCode = reader["STCode"] as string,
                        Ecode = reader["Ecode"] as string,
                        MonthYear = Convert.ToDateTime(reader["MonthYear"]).ToString("yyyy-MM"),
                        PayableSalary = reader["Payable_Salary"] == DBNull.Value ? null : Convert.ToDecimal(reader["Payable_Salary"]),
                        GiventoBank = reader["GiventoBank"] == DBNull.Value ? null : Convert.ToDecimal(reader["GiventoBank"]),
                        PaidByBank = reader["PaidByBank"] == DBNull.Value ? null : Convert.ToDecimal(reader["PaidByBank"]),
                        ReturnByBank = reader["ReturnByBank"] == DBNull.Value ? null : Convert.ToDecimal(reader["ReturnByBank"]),
                        DifferencePayableMinusGiven = reader["DifferencePayableMinusGiven"] == DBNull.Value ? null : Convert.ToDecimal(reader["DifferencePayableMinusGiven"]),
                        DifferencePayableMinusPaid = reader["DifferencePayableMinusPaid"] == DBNull.Value ? null : Convert.ToDecimal(reader["DifferencePayableMinusPaid"]),
                        DifferencePayableMinusReturned = reader["DifferencePayableMinusReturned"] == DBNull.Value ? null : Convert.ToDecimal(reader["DifferencePayableMinusReturned"]),
                        DifferenceGivenMinusPaid = reader["DifferenceGivenMinusPaid"] == DBNull.Value ? null : Convert.ToDecimal(reader["DifferenceGivenMinusPaid"]),
                        DifferenceGivenMinusReturned = reader["DifferenceGivenMinusReturned"] == DBNull.Value ? null : Convert.ToDecimal(reader["DifferenceGivenMinusReturned"])
                    });
                }

                // Read totals
                if (await reader.NextResultAsync() && await reader.ReadAsync())
                {
                    totals = new TotalSummary
                    {
                        TotalPayableSalary = reader["TotalPayableSalary"] == DBNull.Value ? null : Convert.ToDecimal(reader["TotalPayableSalary"]),
                        TotalGivenToBank = reader["TotalGivenToBank"] == DBNull.Value ? null : Convert.ToDecimal(reader["TotalGivenToBank"]),
                        TotalPaidByBank = reader["TotalPaidByBank"] == DBNull.Value ? null : Convert.ToDecimal(reader["TotalPaidByBank"]),
                        TotalReturnByBank = reader["TotalReturnByBank"] == DBNull.Value ? null : Convert.ToDecimal(reader["TotalReturnByBank"]),
                        TotalDifferencePayableMinusGiven = reader["TotalDifferencePayableMinusGiven"] == DBNull.Value ? null : Convert.ToDecimal(reader["TotalDifferencePayableMinusGiven"]),
                        TotalDifferencePayableMinusPaid = reader["TotalDifferencePayableMinusPaid"] == DBNull.Value ? null : Convert.ToDecimal(reader["TotalDifferencePayableMinusPaid"]),
                        TotalDifferencePayableMinusReturned = reader["TotalDifferencePayableMinusReturned"] == DBNull.Value ? null : Convert.ToDecimal(reader["TotalDifferencePayableMinusReturned"]),
                        TotalDifferenceGivenMinusPaid = reader["TotalDifferenceGivenMinusPaid"] == DBNull.Value ? null : Convert.ToDecimal(reader["TotalDifferenceGivenMinusPaid"]),
                        TotalDifferenceGivenMinusReturned = reader["TotalDifferenceGivenMinusReturned"] == DBNull.Value ? null : Convert.ToDecimal(reader["TotalDifferenceGivenMinusReturned"])
                    };
                }

                return new PayrollSummaryResponseDto
                {
                    PayrollRecords = payrollRecords,
                    Totals = totals
                };
            }
            catch (Exception ex)
            {

                throw;
            }
        }



    }
}