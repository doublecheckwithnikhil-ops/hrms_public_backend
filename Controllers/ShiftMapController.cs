
using HRMSAPI.Extension;
using HRMSAPI.Interfaces;
using Microsoft.AspNetCore.Mvc;
using System;
using System.IO;
using System.Security.Claims;
using System.Threading.Tasks;

[Route("api/[controller]")]
[ApiController]
public class ShiftMapController : ControllerBase
{
    private readonly IShiftMapService _shiftMapService;

    public ShiftMapController(IShiftMapService shiftMapService)
    {
        _shiftMapService = shiftMapService ?? throw new ArgumentNullException(nameof(shiftMapService));
    }

    [HttpPost("upload")]
    public async Task<IActionResult> UploadShiftMap([FromForm] IFormFile file)
    {
        try
        {
            if (file == null || file.Length == 0)
                return BadRequest(new { Message = "No file uploaded" });

            var extension = Path.GetExtension(file.FileName).ToLowerInvariant();
            if (extension != ".xlsx" && extension != ".xls")
                return BadRequest(new { Message = "Only Excel files (.xlsx, .xls) are allowed" });
            var identity = HttpContext.User.Identity as ClaimsIdentity;
            var loginDetail = AuthenticUserDetails.GetCurrentUserDetails(identity);
            var (success, message) = await _shiftMapService.UploadShiftMapDataAsync(file, loginDetail.EmployeeId.ToString());

            if (success)
                return Ok(new { Status = true, Message = message });
            else
                return BadRequest(new { Status = false, Message = message });
        }
        catch (Exception ex)
        {
            Console.WriteLine($"Error uploading shift map data: {ex.Message}");
            return StatusCode(500, new { Message = "An error occurred while uploading shift map data." });
        }
    }

    [HttpGet]
    public async Task<IActionResult> GetShiftMapRecords(
        [FromQuery] string? searchTerm = null,
        [FromQuery] string? ecode = null,
        [FromQuery] int page = 1,
        [FromQuery] int pageSize = 10)
    {
        try
        {
            var (records, totalRecords) = await _shiftMapService.GetShiftMapRecordsAsync(searchTerm, ecode, page, pageSize);
            return Ok(new { Records = records, TotalRecords = totalRecords });
        }
        catch (Exception ex)
        {
            Console.WriteLine($"Error retrieving shift map records: {ex.Message}");
            return StatusCode(500, new { Message = "An error occurred while retrieving shift map records." });
        }
    }

   
}
