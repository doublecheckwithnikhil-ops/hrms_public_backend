using ClosedXML.Excel;
using DocumentFormat.OpenXml.Bibliography;
using DocumentFormat.OpenXml.Wordprocessing;
using HRMSAPI.Data;
using HRMSAPI.DTO;
using HRMSAPI.Implementation;
using HRMSAPI.Interfaces;
using MailKit.Search;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using System.Data;
using System.Security.Claims;

namespace HRMSAPI.Controllers
{
    [Route("api/[controller]")]
    [ApiController]
    public class EmployeeController : ControllerBase
    {
        public readonly HRMSContext _context;
        private readonly string savePath = Path.Combine("wwwroot");
        private readonly IEmployeeService _uow;
        private readonly ILogger<EmployeeController> _logger;


        public EmployeeController(HRMSContext context, IEmployeeService uow, ILogger<EmployeeController> logger)
        {
            _uow = uow;
            _context = context;
            _logger = logger;
        }

        [HttpGet("GetEmployee"), Authorize]
        public async Task<IActionResult> Get(int pageNumber = 1, int pageSize = 10, string searchTerm = "")
        {
            var identity = HttpContext.User.Identity as ClaimsIdentity;
            if (identity == null)
                return BadRequest("Authentication Fails");
            else
            {
                var (employees, totalCount, currentPageNumber) = await _uow.EmployeeList(pageNumber, pageSize, searchTerm);
                return Ok(new
                {
                    Employees = employees,
                    TotalCount = totalCount,
                    CurrentPageNumber = currentPageNumber
                });
            }
        }
        [HttpGet("SearchEmployee")]
        public async Task<IActionResult> SearchEmployee(string searchTerm)
        {
            var identity = HttpContext.User.Identity as ClaimsIdentity;
            if (identity == null)
                return BadRequest("Authentication Fails");

            else
            {
                // Call the service to get the search results without pagination
                var employees = await _uow.EmployeeSearchList(searchTerm);
                return Ok(new { Employees = employees.Employees });
            }
        }
        [HttpGet("download-excel")]
        public async Task<IActionResult> DownloadEmployeeExcel(bool isActive = true, bool allEmployee = false, int companyId = 0)
        {
            try
            {
                using (var connection = _context.Database.GetDbConnection())
                {
                    await connection.OpenAsync();
                    using (var command = connection.CreateCommand())
                    {
                        //command.CommandText = "GetEmployeeDetailsforexcel";
                        command.CommandText = "GetEmployeeDetailsforexcel_Ishu";
                        command.CommandType = CommandType.StoredProcedure;

                        // Add parameters
                        command.Parameters.Add(new SqlParameter("@IsActive", SqlDbType.Bit) { Value = isActive });
                        command.Parameters.Add(new SqlParameter("@AllEmployee", SqlDbType.Bit) { Value = allEmployee });
                        command.Parameters.Add(new SqlParameter("@CompanyId", SqlDbType.Int) { Value = companyId });

                        using (var reader = await command.ExecuteReaderAsync())
                        {
                            // Create a DataTable to hold the results
                            var dataTable = new DataTable();
                            dataTable.Load(reader);

                            // Create Excel workbook and worksheet
                            using (var workbook = new XLWorkbook())
                            {
                                var worksheet = workbook.Worksheets.Add("EmployeeDetails");
                                // Set the entire column F to short date format
                                worksheet.Column(6).Style.DateFormat.Format = "dd-mm-yyyy"; // F is column 6
                                                                                            // Add headers with formatting
                                for (int i = 0; i < dataTable.Columns.Count; i++)
                                {
                                    worksheet.Cell(1, i + 1).Value = dataTable.Columns[i].ColumnName;
                                    worksheet.Cell(1, i + 1).Style.Font.Bold = true;
                                    worksheet.Cell(1, i + 1).Style.Fill.BackgroundColor = XLColor.LightGray;
                                    worksheet.Cell(1, i + 1).Style.Alignment.Horizontal = XLAlignmentHorizontalValues.Center;
                                }

                                // Add data
                                for (int i = 0; i < dataTable.Rows.Count; i++)
                                {
                                    for (int j = 0; j < dataTable.Columns.Count; j++)
                                    {
                                        var cellValue = dataTable.Rows[i][j]?.ToString();
                                        worksheet.Cell(i + 2, j + 1).Value = cellValue;

                                        // Apply specific formatting for date columns
                                        if (dataTable.Columns[j].ColumnName is "DateOfBirth" or "DOJ" or "FamilyMemberDOB"
                                            or "PreviousCompanyFrom" or "PreviousCompanyTo" or "DateOfResignation" or "DateOfLeft")
                                        {
                                            if (DateTime.TryParse(cellValue, out _))
                                            {
                                                worksheet.Cell(i + 2, j + 1).Style.DateFormat.Format = "dd-mm-yyyy";
                                            }
                                        }
                                        // Apply number formatting for salary columns
                                        else if (dataTable.Columns[j].ColumnName is "InHandSalary" or "LastCTCAnnual")
                                        {
                                            if (decimal.TryParse(cellValue, out _))
                                            {
                                                worksheet.Cell(i + 2, j + 1).Style.NumberFormat.Format = "#,##0.00";
                                            }
                                        }
                                    }
                                }

                                // Auto-fit columns and freeze header row
                                worksheet.Columns().AdjustToContents();
                                worksheet.SheetView.FreezeRows(1);

                                // Save to memory stream
                                using (var stream = new MemoryStream())
                                {
                                    workbook.SaveAs(stream);
                                    var content = stream.ToArray();
                                    return File(
                                        content,
                                        "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet",
                                        $"EmployeeDetails_{DateTime.Now:yyyyMMdd_HHmmss}.xlsx"
                                    );
                                }
                            }
                        }
                    }
                }
            }
            catch (SqlException ex)
            {
                return StatusCode(500, $"Database error: {ex.Message}");
            }
            catch (Exception ex)
            {
                return StatusCode(500, $"An error occurred: {ex.Message}");
            }
        }
        [HttpGet("{id}")]
        public async Task<IActionResult> GetEmployeeById(long id)
        {
            var (success, employee, message) = await _uow.GetEmployeeByIdAsync(id);
            if (success)
            {
                return Ok(new { success = true, data = employee, message });
            }
            return NotFound(new { success = false, message });
        }

        [HttpPost("upsert")]
        public async Task<IActionResult> UpsertEmployee([FromForm] DCEmployeeDto employee, [FromForm] EmployeeDocs files)
        {
            var (success, message) = await _uow.UpsertEmployeeAsync(employee, files);
            return success ? Ok(new { success = true, message }) : BadRequest(new { success = false, message });
        }

        [HttpPost("statusofemployee")]
        public async Task<IActionResult> EmployeeStatus(long id, [FromQuery] string LastUpdatedBy, bool isactive = false)
        {
            var emp = await _context.tblEmployees.FindAsync(id);
            if (emp == null)
                return NotFound();

            emp.IsActive = isactive;
            emp.IsDeleted = !isactive;
            emp.LastUpdatedBy = string.IsNullOrWhiteSpace(LastUpdatedBy) ? "System" : LastUpdatedBy;
            emp.DeletedOn = DateTime.UtcNow;

            await _context.SaveChangesAsync();
            return Ok(new { success = true });
        }

        [HttpGet("GetSalaryDetailsByEcode_Web")]
        public async Task<IActionResult> GetSalaryDetailsByEcode(string ecode, string month)
        {
            try
            {
               
                var result = await _uow.GetSalaryDetailsByEcode(ecode, month);

                if (result == null)
                    return NotFound(new { message = $"Data not found." });

                return Ok(result);
            }
            catch (SqlException ex)
            {
                return StatusCode(500, new { message = "Database error occurred.", error = ex.Message });
            }
            catch (Exception ex)
            {
                return StatusCode(500, new { message = "An unexpected error occurred.", error = ex.Message });
            }
        }

        [HttpGet("GetAllSalarySlipsDetail")]
        public async Task<IActionResult> GetAllSalarySlips([FromQuery] string month, [FromQuery] int pageNumber = 1, [FromQuery] int pageSize = 10, [FromQuery] string? searchTerm = "")
        {
            if (string.IsNullOrWhiteSpace(month))
            {
                return BadRequest("Month is required.");
            }

            try
            {
                var result = await _uow.GetAllSalarySlipsDetails(month, pageNumber, pageSize, searchTerm);
                return Ok(result);
            }
            catch (Exception ex)
            {

                return StatusCode(500, $"Internal server error: {ex.Message}");
            }
        }

        [HttpGet("GetEmployee_HoldList")]
        public async Task<IActionResult> GetEmployee_HoldList(int pageNumber = 1, int pageSize = 10, string searchTerm = "")
        {
            _logger.LogInformation("Fetching employee list with pageNumber: {PageNumber}, pageSize: {PageSize}, searchTerm: {SearchTerm}", pageNumber, pageSize, searchTerm);
            try
            {
                var identity = HttpContext.User.Identity as ClaimsIdentity;
                if (identity == null)
                {
                    _logger.LogWarning("Authentication failed: No identity provided");
                    return BadRequest("Authentication Fails");
                }

                var (employees, totalCount, currentPageNumber) = await _uow.GetEmployee_HoldList(pageNumber, pageSize, searchTerm);
                _logger.LogInformation("Employee list fetched successfully. TotalCount: {TotalCount}, CurrentPageNumber: {CurrentPageNumber}", totalCount, currentPageNumber);

                return Ok(new
                {
                    Employees = employees,
                    TotalCount = totalCount,
                    CurrentPageNumber = currentPageNumber
                });
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error fetching employee list");
                return StatusCode(500, new { Status = false, Message = ex.Message });
            }
        }

        [HttpPost("SendOfferLetters")]
        public async Task<IActionResult> SendOfferLetters([FromQuery] string employeeIds)
        {
            try
            {
                await _uow.SendOfferLetters(employeeIds);
                return Ok("Offer letter sending process completed.");
            }
            catch (Exception ex)
            {

                return StatusCode(500, $"Internal server error: {ex.Message}");
            }
           
        }








    }
}
