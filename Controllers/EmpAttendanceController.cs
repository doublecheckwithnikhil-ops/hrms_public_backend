using ClosedXML.Excel;
using HRMSAPI.Data;
using HRMSAPI.DTO;
using HRMSAPI.Extension;
using HRMSAPI.Interfaces;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using System.Security.Claims;

namespace HRMSAPI.Controllers
{
    [ApiController]
    [Route("api/[controller]")]
    public partial class EmpAttendanceController : ControllerBase
    {
        private readonly IEmpAttendanceService _service;
        public readonly HRMSContext _context;
        public EmpAttendanceController(IEmpAttendanceService service, HRMSContext context)
        {
            _service = service;
            _context = context;
        }

        [HttpPost("refreshattendace"), Authorize]
        public async Task<IActionResult> RefreshAttendanceAsync()
        {
            await _service.FetchAndSaveAttendanceAsync();
            return Ok("Attendance data refreshed successfully.");
        }
        [HttpPost("refreshmultipunchattendace")]
        [AllowAnonymous]
        public async Task<IActionResult> FetchAndSavePunchesAsync()
        {
            await _service.FetchAndSavePunchesAsync();
            return Ok("Attendance data refreshed successfully.");
        }
      
        [HttpPost("GetMonthlyAttendance")]
        public async Task<IActionResult> GetMonthlyAttendance([FromBody] AttendanceGetDto request)
        {
            try
            {
                // Convert month and year to date range
                DateTime fromDate = new DateTime(request.Year, request.Month, 1);
                DateTime toDate = fromDate.AddMonths(1).AddDays(-1);

                var fromDateParam = new SqlParameter("@FromDate", fromDate);
                var toDateParam = new SqlParameter("@ToDate", toDate);
                var ecodeParam = new SqlParameter("@ECode", (object?)request.ECode ?? DBNull.Value);

                var result = await _service.FetchAttendance(request.Month, request.Year, request.ECode);

                return Ok(result);
            }
            catch (Exception ex)
            {
                return StatusCode(500, $"Error: {ex.Message}");
            }
        }

        [HttpPost("regularization")]
        [Authorize]
        public async Task<IActionResult> CreateAttendanceRequest([FromForm] AttendanceRegularizationRequestDto requestDto, IFormFile? attachment)
        {
            var userIdentity = User.Identity as ClaimsIdentity;
            if (userIdentity == null || !userIdentity.IsAuthenticated)
            {
                return Unauthorized(new ResponseDto
                {
                    Status = false,
                    Message = "User is not authenticated."
                });
            }

            var loginDetail = AuthenticUserDetails.GetCurrentUserDetails(userIdentity);
            var updatedBy = userIdentity.FindFirst("EmployeeId")?.Value;

            if (string.IsNullOrEmpty(updatedBy))
            {
                return Unauthorized(new ResponseDto
                {
                    Status = false,
                    Message = "Employee ID not found in user claims."
                });
            }

            try
            {
                string? fileUrl = null;

                if (attachment != null && attachment.Length > 0)
                {
                    // Create folder path
                    var folderName = $"AttendanceFiles/{DateTime.Now:yyyyMMddHHmmssfff}";
                    var folderPath = Path.Combine(Directory.GetCurrentDirectory(), "wwwroot", folderName);

                    Directory.CreateDirectory(folderPath);

                    // Save file
                    var filePath = Path.Combine(folderPath, attachment.FileName);
                    using (var stream = new FileStream(filePath, FileMode.Create))
                    {
                        await attachment.CopyToAsync(stream);
                    }

                    // Generate file URL
                    fileUrl = $"{Request.Scheme}://{Request.Host}/" + folderName + "/" + attachment.FileName;
                }

                var requestId = await _service.CreateAttendanceRequestAsync(requestDto, loginDetail, fileUrl);

                return Ok(new ResponseDto
                {
                    Status = true,
                    Message = "Attendance request created successfully.",
                    Data = new { AttendanceRequestId = requestId }
                });
            }
            catch (Exception ex)
            {
                return StatusCode(500, new ResponseDto
                {
                    Status = false,
                    Message = GetFullErrorMessage(ex)
                });
            }
        }

        private string GetFullErrorMessage(Exception ex)
        {
            return ex.InnerException?.Message ?? ex.Message;
        }

        [HttpGet("RegularizeRequestsformanager/{managerId}"), Authorize]
        public async Task<IActionResult> GetRegularizationRequests(
      long managerId,
      int statusId = 0, // New parameter with default value 0
      int pageNumber = 1,
      int pageSize = 10,
      string? searchTerm = null)
        {
            var identity = HttpContext.User.Identity as ClaimsIdentity;

            var loginDetail = AuthenticUserDetails.GetCurrentUserDetails(identity);

            string role = loginDetail.role;

            var data = await _service.GetRegularizationRequestsAsync(managerId, role, statusId, pageNumber, pageSize, searchTerm);
            return Ok(new
            {
                Status = true,
                Message = "Data fetched successfully",
                Data = data.Data,
                TotalRecords = data.TotalRecords,
                PageNumber = pageNumber,
                PageSize = pageSize
            });
        }

        [HttpPost("UpdateRegularizeRequestStatus/{requestId}"), Authorize]
        
        public async Task<IActionResult> UpdateAttendanceRequestStatus(int requestId,[FromBody] UpdateAttendanceRequestDto updateDto)
   
        {
            var userIdentity = User.Identity as ClaimsIdentity;
            if (userIdentity == null || !userIdentity.IsAuthenticated)
                return Unauthorized(new { Status = false, Message = "User is not authenticated" });

            var updatedBy = userIdentity.FindFirst("EmployeeId")?.Value;
            if (string.IsNullOrEmpty(updatedBy))
                return BadRequest(new { Status = false, Message = "Unable to determine user identity from token" });

            try
            {
                var result = await _service.UpdateAttendanceRequestStatusAsync(requestId, updateDto, updatedBy);

                if (!result)
                {
                    return NotFound(new
                    {
                        status = "error",
                        message = "Attendance request not found or could not be updated",
                        data = (object)null
                    });
                }

                return Ok(new
                {
                    status = "success",
                    message = "Attendance request updated successfully",
                    data = new
                    {
                        requestId = requestId,
                        statusId = updateDto.StatusId
                    }
                });
            }
            catch (ArgumentException ex)
            {
                return BadRequest(new
                {
                    status = "error",
                    message = ex.Message,
                    data = (object)null
                });
            }
            catch (Exception ex)
            {
                // Log error details here if not already logged in service
                return StatusCode(500, new
                {
                    status = "error",
                    message = "An error occurred while updating the attendance request",
                    data = ex.Message
                });
            }
        }
        [NonAction]
        public async Task<IActionResult> DownloadMonthlyPunchesExcelold([FromBody] AttendanceRangeGetDto request)
        {
            try
            {
                var data = await _service.FetchPunchesRange(request.FromDate, request.ToDate, request.ECode);

                using var workbook = new XLWorkbook();
                var worksheet = workbook.Worksheets.Add("Punches");

                // Headers (unchanged)
                worksheet.Cell(1, 1).Value = "EmployeeName";
                worksheet.Cell(1, 2).Value = "ECode";
                worksheet.Cell(1, 3).Value = "DesignationName";
                worksheet.Cell(1, 4).Value = "LocationName";
                worksheet.Cell(1, 5).Value = "STCode";
                worksheet.Cell(1, 6).Value = "DepartmentName";
                worksheet.Cell(1, 7).Value = "MachineType";
                worksheet.Cell(1, 8).Value = "AttendanceDate";
                worksheet.Cell(1, 9).Value = "Punch1";
                worksheet.Cell(1, 10).Value = "Punch2";
                worksheet.Cell(1, 11).Value = "Punch3";
                worksheet.Cell(1, 12).Value = "Punch4";
                worksheet.Cell(1, 13).Value = "Punch5";
                worksheet.Cell(1, 14).Value = "Punch6";
                worksheet.Cell(1, 15).Value = "Punch7";
                worksheet.Cell(1, 16).Value = "Punch8";
                worksheet.Cell(1, 17).Value = "Punch9";
                worksheet.Cell(1, 18).Value = "Punch10";
                worksheet.Cell(1, 19).Value = "Punch11";
                worksheet.Cell(1, 20).Value = "Punch12";
                worksheet.Cell(1, 21).Value = "PunchIn";
                worksheet.Cell(1, 22).Value = "PunchOut";
                worksheet.Cell(1, 23).Value = "TotalWorkingMinutes";
                worksheet.Cell(1, 24).Value = "Status";

                // Set column formats (unchanged)
                worksheet.Column(8).Style.DateFormat.Format = "yyyy-mm-dd"; // AttendanceDate
                worksheet.Columns(9, 20).Style.DateFormat.Format = "hh:mm:ss"; // Punch1 to Punch12
                worksheet.Column(21).Style.DateFormat.Format = "hh:mm:ss"; // PunchIn
                worksheet.Column(22).Style.DateFormat.Format = "hh:mm:ss"; // PunchOut
                worksheet.Column(23).Style.NumberFormat.Format = "0.00"; // TotalWorkingHours

                int row = 2;
                foreach (var item in data)
                {
                    worksheet.Cell(row, 1).Value = item.EmployeeName ?? "NA";
                    worksheet.Cell(row, 2).Value = item.ECode ?? "";
                    worksheet.Cell(row, 3).Value = item.DesignationName ?? "N/A";
                    worksheet.Cell(row, 4).Value = item.LocationName ?? "N/A";
                    worksheet.Cell(row, 5).Value = item.STCode ?? "N/A";
                    worksheet.Cell(row, 6).Value = item.DepartmentName ?? "N/A";
                    worksheet.Cell(row, 7).Value = item.MachineType ?? "N/A";
                    worksheet.Cell(row, 8).Value = item.AttendanceDate?.ToString("yyyy-MM-dd") ?? "";
                    worksheet.Cell(row, 9).Value = item.Punch1 == "00:00:00" ? "" : item.Punch1;
                    worksheet.Cell(row, 10).Value = item.Punch2 == "00:00:00" ? "" : item.Punch2;
                    worksheet.Cell(row, 11).Value = item.Punch3 == "00:00:00" ? "" : item.Punch3;
                    worksheet.Cell(row, 12).Value = item.Punch4 == "00:00:00" ? "" : item.Punch4;
                    worksheet.Cell(row, 13).Value = item.Punch5 == "00:00:00" ? "" : item.Punch5;
                    worksheet.Cell(row, 14).Value = item.Punch6 == "00:00:00" ? "" : item.Punch6;
                    worksheet.Cell(row, 15).Value = item.Punch7 == "00:00:00" ? "" : item.Punch7;
                    worksheet.Cell(row, 16).Value = item.Punch8 == "00:00:00" ? "" : item.Punch8;
                    worksheet.Cell(row, 17).Value = item.Punch9 == "00:00:00" ? "" : item.Punch9;
                    worksheet.Cell(row, 18).Value = item.Punch10 == "00:00:00" ? "" : item.Punch10;
                    worksheet.Cell(row, 19).Value = item.Punch11 == "00:00:00" ? "" : item.Punch11;
                    worksheet.Cell(row, 20).Value = item.Punch12 == "00:00:00" ? "" : item.Punch12;
                    worksheet.Cell(row, 21).Value = item.PunchIn.HasValue ? item.PunchIn.Value.ToString(@"hh\:mm\:ss") : "";
                    worksheet.Cell(row, 22).Value = item.PunchOut.HasValue ? item.PunchOut.Value.ToString(@"hh\:mm\:ss") : "";
                    worksheet.Cell(row, 23).Value = item.TotalWorkingHours;
                    worksheet.Cell(row, 24).Value = item.Status ?? "Absent";

                    row++;
                }

                // Auto-adjust column widths
                worksheet.Columns().AdjustToContents();

                using var stream = new MemoryStream();
                workbook.SaveAs(stream);
                stream.Position = 0;

                string fileName = $"Punches_{request.FromDate:yyyyMMdd}_to_{request.ToDate:yyyyMMdd}.xlsx";
                return File(stream.ToArray(),
                            "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet",
                            fileName);
            }
            catch (Exception ex)
            {
                return StatusCode(500, $"Error: {ex.Message}");
            }
        }
        [HttpPost("DownloadMonthlyAttendanceExcel"), Authorize]
        public async Task<IActionResult> DownloadMonthlyPunchesExcel([FromBody] AttendanceRangeGetDto request)
        {
            try
            {
                if (request == null)
                {
                    return BadRequest("Request cannot be null.");
                }

                var data = await _service.FetchPunchesRange(request.FromDate, request.ToDate, request.ECode);

                using var workbook = new XLWorkbook();
                var worksheet = workbook.Worksheets.Add("Punches");

                // Headers
                worksheet.Cell(1, 1).Value = "EmployeeName";
                worksheet.Cell(1, 2).Value = "ECode";
                worksheet.Cell(1, 3).Value = "DesignationName";
                worksheet.Cell(1, 4).Value = "LocationName";
                worksheet.Cell(1, 5).Value = "STCode";
                worksheet.Cell(1, 6).Value = "DepartmentName";
                worksheet.Cell(1, 7).Value = "MachineType";
                worksheet.Cell(1, 8).Value = "AttendanceDate";
                worksheet.Cell(1, 9).Value = "Punch1";
                worksheet.Cell(1, 10).Value = "Punch2";
                worksheet.Cell(1, 11).Value = "Punch3";
                worksheet.Cell(1, 12).Value = "Punch4";
                worksheet.Cell(1, 13).Value = "Punch5";
                worksheet.Cell(1, 14).Value = "Punch6";
                worksheet.Cell(1, 15).Value = "Punch7";
                worksheet.Cell(1, 16).Value = "Punch8";
                worksheet.Cell(1, 17).Value = "Punch9";
                worksheet.Cell(1, 18).Value = "Punch10";
                worksheet.Cell(1, 19).Value = "Punch11";
                worksheet.Cell(1, 20).Value = "Punch12";
                worksheet.Cell(1, 21).Value = "PunchIn";
                worksheet.Cell(1, 22).Value = "PunchOut";
                worksheet.Cell(1, 23).Value = "TotalWorkingMinutes";
                worksheet.Cell(1, 24).Value = "LateMinutes";
                worksheet.Cell(1, 25).Value = "EarlyMinutes";
                worksheet.Cell(1, 26).Value = "TotalMonthlyWorkingHours";
                worksheet.Cell(1, 27).Value = "Status";
                worksheet.Cell(1, 28).Value = "RegularizePunchIn";
                worksheet.Cell(1, 29).Value = "RegularizePunchOut";
                worksheet.Cell(1, 30).Value = "IsRegularize";
                worksheet.Cell(1, 31).Value = "TotalWorkingDays";

                // Set column formats
                worksheet.Column(8).Style.DateFormat.Format = "yyyy-mm-dd"; // AttendanceDate
                worksheet.Columns(9, 20).Style.DateFormat.Format = "hh:mm:ss"; // Punch1 to Punch12
                worksheet.Column(21).Style.DateFormat.Format = "hh:mm:ss"; // PunchIn
                worksheet.Column(22).Style.DateFormat.Format = "hh:mm:ss"; // PunchOut
                worksheet.Column(24).Style.NumberFormat.Format = "0"; // LateMinutes as integer
                worksheet.Column(25).Style.NumberFormat.Format = "0"; // EarlyMinutes as integer
                worksheet.Column(28).Style.DateFormat.Format = "hh:mm:ss"; // RegularizePunchIn
                worksheet.Column(29).Style.DateFormat.Format = "hh:mm:ss"; // RegularizePunchOut
                worksheet.Column(31).Style.NumberFormat.Format = "0.0"; // TotalWorkingDays as decimal

                int row = 2;
                foreach (var item in data ?? Enumerable.Empty<PunchFetchDto>())
                {
                    worksheet.Cell(row, 1).Value = item.EmployeeName ?? "NA";
                    worksheet.Cell(row, 2).Value = item.ECode ?? "";
                    worksheet.Cell(row, 3).Value = item.DesignationName ?? "N/A";
                    worksheet.Cell(row, 4).Value = item.LocationName ?? "N/A";
                    worksheet.Cell(row, 5).Value = item.STCode ?? "N/A";
                    worksheet.Cell(row, 6).Value = item.DepartmentName ?? "N/A";
                    worksheet.Cell(row, 7).Value = item.MachineType ?? "N/A";
                    worksheet.Cell(row, 8).Value = item.AttendanceDate.HasValue ? item.AttendanceDate.Value.ToString("yyyy-MM-dd") : "";
                    worksheet.Cell(row, 9).Value = item.Punch1 == "00:00:00" ? "" : (item.Punch1 ?? "");
                    worksheet.Cell(row, 10).Value = item.Punch2 == "00:00:00" ? "" : (item.Punch2 ?? "");
                    worksheet.Cell(row, 11).Value = item.Punch3 == "00:00:00" ? "" : (item.Punch3 ?? "");
                    worksheet.Cell(row, 12).Value = item.Punch4 == "00:00:00" ? "" : (item.Punch4 ?? "");
                    worksheet.Cell(row, 13).Value = item.Punch5 == "00:00:00" ? "" : (item.Punch5 ?? "");
                    worksheet.Cell(row, 14).Value = item.Punch6 == "00:00:00" ? "" : (item.Punch6 ?? "");
                    worksheet.Cell(row, 15).Value = item.Punch7 == "00:00:00" ? "" : (item.Punch7 ?? "");
                    worksheet.Cell(row, 16).Value = item.Punch8 == "00:00:00" ? "" : (item.Punch8 ?? "");
                    worksheet.Cell(row, 17).Value = item.Punch9 == "00:00:00" ? "" : (item.Punch9 ?? "");
                    worksheet.Cell(row, 18).Value = item.Punch10 == "00:00:00" ? "" : (item.Punch10 ?? "");
                    worksheet.Cell(row, 19).Value = item.Punch11 == "00:00:00" ? "" : (item.Punch11 ?? "");
                    worksheet.Cell(row, 20).Value = item.Punch12 == "00:00:00" ? "" : (item.Punch12 ?? "");
                    worksheet.Cell(row, 21).Value = item.PunchIn.HasValue ? item.PunchIn.Value.ToString(@"hh\:mm\:ss") : "";
                    worksheet.Cell(row, 22).Value = item.PunchOut.HasValue ? item.PunchOut.Value.ToString(@"hh\:mm\:ss") : "";
                    worksheet.Cell(row, 23).Value = item.TotalWorkingMinutes ?? "0 hours and 00 minutes";
                    worksheet.Cell(row, 24).Value = item.LateMinutes;
                    worksheet.Cell(row, 25).Value = item.EarlyMinutes;
                    worksheet.Cell(row, 26).Value = item.TotalMonthlyWorkingHours ?? "0 hours and 00 minutes";
                    worksheet.Cell(row, 27).Value = item.Status ?? "Absent";
                    worksheet.Cell(row, 28).Value = !string.IsNullOrEmpty(item.RegularizePunchIn) ? item.RegularizePunchIn : "";
                    worksheet.Cell(row, 29).Value = !string.IsNullOrEmpty(item.RegularizePuncOut) ? item.RegularizePuncOut : "";
                    worksheet.Cell(row, 30).Value = (XLCellValue)item.IsRegularize;
                    worksheet.Cell(row, 31).Value = item.TotalWorkingDays;

                    row++;
                }

                // Auto-adjust column widths
                worksheet.Columns().AdjustToContents();

                using var stream = new MemoryStream();
                workbook.SaveAs(stream);
                stream.Position = 0;

                string fileName = $"Punches_{request.FromDate:yyyyMMdd}_to_{request.ToDate:yyyyMMdd}.xlsx";
                return File(stream.ToArray(),
                            "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet",
                            fileName);
            }
            catch (Exception ex)
            {
                return StatusCode(500, $"Error generating Excel file: {ex.Message}");
            }
        }

        [HttpPost("DownloadMonthlyAttendance")]
        public async Task<IActionResult> DownloadMonthlyAttendance([FromBody] AttendanceRangeGetDto request)
        {
            try
            {
                if (request == null)
                {
                    return BadRequest("Request cannot be null.");
                }

                var data = await _service.FetchPunchesRange(request.FromDate, request.ToDate, request.ECode);
                if (data != null && data.Count > 0) {
                    return Ok(new { 
                        Status = true,
                        Message = "Fetched Successfully",
                        Data = data
                    });
                }
                return NotFound(new { 
                    Status = false,
                    Message = "No Data Found",
                    Data = new { }
                });
            }
            catch (Exception ex)
            {
                return StatusCode(400, $"Error : {ex.Message}");
            }
        }
        [HttpGet("GetRegularizationRequestsself"), Authorize]
        public async Task<IActionResult> GetRegularizationRequestsself()
        {
            var identity = HttpContext.User.Identity as ClaimsIdentity;

            var loginDetail = AuthenticUserDetails.GetCurrentUserDetails(identity);

            long employeeid = Convert.ToInt64(loginDetail.EmployeeId);

            var data = await _service.GetRegularizationRequestsSelfAsync(employeeid);
            return Ok(new
            {
                Status = true,
                Message = "Data fetched successfully",
                Data = data
            });
        }
    }
}

