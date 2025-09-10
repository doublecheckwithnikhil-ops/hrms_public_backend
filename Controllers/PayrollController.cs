using HRMSAPI.Implementation;
using HRMSAPI.Interfaces;
using Microsoft.AspNetCore.Mvc;
using System;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Http;
using System.IO;
using ClosedXML.Excel;

namespace HRMSAPI.Controllers
{
    [Route("api/[controller]")]
    [ApiController]
    public class PayrollController : ControllerBase
    {
        private readonly IPayrollService _payrollRepository;

        public PayrollController(IPayrollService payrollRepository)
        {
            _payrollRepository = payrollRepository;
        }

        [HttpGet("list")]
        public async Task<IActionResult> ListPayroll(
    [FromQuery] string? searchTerm = null,
    [FromQuery] string? ecode = null,
    [FromQuery] long? employeeId = null,
    [FromQuery] string? location = null,
    [FromQuery] int page = 1,
    [FromQuery] int pageSize = 10)
        {
            try
            {
                var (records, totalRecords) = await _payrollRepository.GetPayrollRecordsAsync(
                    searchTerm, ecode, employeeId, location, page, pageSize);

                var response = new
                {
                    TotalRecords = totalRecords,
                    Page = page,
                    PageSize = pageSize,
                    Data = records
                };

                return Ok(response);
            }
            catch (Exception ex)
            {
                Console.WriteLine($"Error listing payroll: {ex.Message}");
                return StatusCode(500, new { Message = "An error occurred while retrieving payroll records." });
            }
        }

        [HttpPost("upload")]
        public async Task<IActionResult> UploadPayroll([FromForm] IFormFile file)
        {
            try
            {
                if (file == null || file.Length == 0)
                    return BadRequest(new { Message = "No file uploaded" });


                // Validate file extension
                var extension = Path.GetExtension(file.FileName).ToLowerInvariant();
                if (extension != ".xlsx" && extension != ".xls")
                    return BadRequest(new { Message = "Only Excel files (.xlsx, .xls) are allowed" });

                var (success, message) = await _payrollRepository.UploadPayrollDataAsync(file, "0");

                if (success)
                    return Ok(new { Status =true,Message = message });
                else
                    return BadRequest(new { Status = false,Message = message });
            }
            catch (Exception ex)
            {
                Console.WriteLine($"Error uploading payroll: {ex.Message}");
                return StatusCode(500, new { Message = "An error occurred while uploading payroll data." });
            }
        }
        [HttpGet("download-excel")]
        public async Task<IActionResult> DownloadPayrollExcel(
         [FromQuery] string? searchTerm = null,
         [FromQuery] string? ecode = null,
         [FromQuery] long? employeeId = null,
         [FromQuery] string? location = null)
        {
            try
            {
                // Fetch all records without pagination
                var (records, _) = await _payrollRepository.GetPayrollRecordsAsync(
                    searchTerm, ecode, employeeId, location, fetchAll: true);

                // Create Excel workbook
                using var workbook = new XLWorkbook();
                var worksheet = workbook.Worksheets.Add("Payroll Records");

                // Define headers
                worksheet.Cell(1, 1).Value = "Employee Payroll ID";
                worksheet.Cell(1, 2).Value = "Ecode";
                worksheet.Cell(1, 3).Value = "Location";
                worksheet.Cell(1, 4).Value = "Employee ID";
                worksheet.Cell(1, 5).Value = "Full Name";
                worksheet.Cell(1, 6).Value = "Email Address";
                worksheet.Cell(1, 7).Value = "Month Year";
                worksheet.Cell(1, 8).Value = "BGT Salary";
                worksheet.Cell(1, 9).Value = "Payable Days";
                worksheet.Cell(1, 10).Value = "Gross Salary";
                worksheet.Cell(1, 11).Value = "Total Deduction";
                worksheet.Cell(1, 12).Value = "Payable Salary";
                worksheet.Cell(1, 13).Value = "PF";
                worksheet.Cell(1, 14).Value = "ESI";
                worksheet.Cell(1, 15).Value = "TDS";
                worksheet.Cell(1, 16).Value = "P TAX";
                worksheet.Cell(1, 17).Value = "Cash Short";
                worksheet.Cell(1, 18).Value = "Diesel";
                worksheet.Cell(1, 19).Value = "Penalty";
                worksheet.Cell(1, 20).Value = "Loan";
                worksheet.Cell(1, 21).Value = "OT Amount";
                worksheet.Cell(1, 22).Value = "Incentive Amount";
                worksheet.Cell(1, 23).Value = "Fooding Allowance";
                worksheet.Cell(1, 24).Value = "Arrears";
                worksheet.Cell(1, 25).Value = "Extra Days Allowance";
                worksheet.Cell(1, 26).Value = "Created On";
                worksheet.Cell(1, 27).Value = "Created By";
                worksheet.Cell(1, 28).Value = "Last Updated On";
                worksheet.Cell(1, 29).Value = "Last Updated By";

                // Populate data
                for (int i = 0; i < records.Count; i++)
                {
                    var record = records[i];
                    worksheet.Cell(i + 2, 1).Value = record.EmployeePayRollId;
                    worksheet.Cell(i + 2, 2).Value = record.Ecode;
                    worksheet.Cell(i + 2, 3).Value = record.Location;
                    worksheet.Cell(i + 2, 4).Value = record.EmployeeId;
                    worksheet.Cell(i + 2, 5).Value = record.FullName;
                    worksheet.Cell(i + 2, 6).Value = record.EmailAddress;
                    worksheet.Cell(i + 2, 7).Value = record.MonthYear;
                    worksheet.Cell(i + 2, 8).Value = record.BGT_Salary;
                    worksheet.Cell(i + 2, 9).Value = record.Payable_Days;
                    worksheet.Cell(i + 2, 10).Value = record.Gross_Salary;
                    worksheet.Cell(i + 2, 11).Value = record.Total_Deduction;
                    worksheet.Cell(i + 2, 12).Value = record.Payable_Salary;
                    worksheet.Cell(i + 2, 13).Value = record.PF;
                    worksheet.Cell(i + 2, 14).Value = record.ESI;
                    worksheet.Cell(i + 2, 15).Value = record.TDS;
                    worksheet.Cell(i + 2, 16).Value = record.P_TAX;
                    worksheet.Cell(i + 2, 17).Value = record.CASH_SHORT;
                    worksheet.Cell(i + 2, 18).Value = record.DIESEL;
                    worksheet.Cell(i + 2, 19).Value = record.PENALTY;
                    worksheet.Cell(i + 2, 20).Value = record.LOAN;
                    worksheet.Cell(i + 2, 21).Value = record.OT_AMT;
                    worksheet.Cell(i + 2, 22).Value = record.INCENTIVE_AMT;
                    worksheet.Cell(i + 2, 23).Value = record.FOODING_ALL;
                    worksheet.Cell(i + 2, 24).Value = record.ARRERS;
                    worksheet.Cell(i + 2, 25).Value = record.EXTRA_DAYS_ALLOWANCE;
                    worksheet.Cell(i + 2, 26).Value = record.CretedOn;
                    worksheet.Cell(i + 2, 27).Value = record.CreatedBy;
                    worksheet.Cell(i + 2, 28).Value = record.LastUpdatedOn;
                    worksheet.Cell(i + 2, 29).Value = record.LastUpdatedBy;
                }

                // Auto-fit columns for better readability
                worksheet.Columns().AdjustToContents();

                // Save workbook to memory stream
                using var stream = new MemoryStream();
                workbook.SaveAs(stream);
                stream.Position = 0;

                // Return Excel file
                var fileName = $"Payroll_Records_{DateTime.UtcNow:yyyyMMddHHmmss}.xlsx";
                return File(stream.ToArray(), "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet", fileName);
            }
            catch (Exception ex)
            {
                Console.WriteLine($"Error generating payroll Excel: {ex.Message}");
                return StatusCode(500, new { Message = "An error occurred while generating the payroll Excel file." });
            }
        }
        [HttpGet("payroll-summary")]
        public async Task<IActionResult> GetPayrollSummary(
          [FromQuery] DateTime startDate,
          [FromQuery] DateTime endDate,
          [FromQuery] int pageNumber = 1,
          [FromQuery] int pageSize = 10)
        {
            try
            {
                var result = await _payrollRepository.GetPayrollSummaryAsync(startDate, endDate, pageNumber, pageSize);
                return Ok(new
                {
                    Status = true,
                    Message = "Payroll summary retrieved successfully",
                    Data = result
                });
            }
            catch (Exception ex)
            {
                return StatusCode(StatusCodes.Status500InternalServerError, new
                {
                    Status = false,
                    Message = "An error occurred while retrieving payroll summary",
                    Error = ex.Message
                });
            }
        }
    }
}