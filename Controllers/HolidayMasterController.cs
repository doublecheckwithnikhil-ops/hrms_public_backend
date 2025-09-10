using HRMSAPI.DTO;
using HRMSAPI.Interfaces;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Logging;
using System;
using System.Threading.Tasks;

namespace HRMSAPI.Controllers
{
    [ApiController]
    [Route("api/[controller]")]
    // [Authorize]
    public class HolidayMasterController : ControllerBase
    {
        private readonly IHolidayMasterService _holidayService;
        private readonly ILogger<HolidayMasterController> _logger;

        public HolidayMasterController(IHolidayMasterService holidayService, ILogger<HolidayMasterController> logger)
        {
            _holidayService = holidayService ?? throw new ArgumentNullException(nameof(holidayService));
            _logger = logger ?? throw new ArgumentNullException(nameof(logger));
        }

        /// <summary>
        /// Create a new holiday (error if already exists)
        /// </summary>
        /// <param name="holidayDto">Holiday data</param>
        /// <returns>Success status</returns>
        [HttpPost("upsert")]
        public async Task<IActionResult> UpsertHoliday([FromBody] HolidayMasterUpsertDto holidayDto)
        {
            try
            {
                if (!ModelState.IsValid)
                {
                    return BadRequest(ModelState);
                }

                var result = await _holidayService.UpsertHolidayAsync(holidayDto);
                return StatusCode((int)result.Code, new
                {
                    Status = result.Status,
                    Message = result.Message
                });
            }
            catch (ArgumentException ex)
            {
                _logger.LogWarning(ex, "Validation error in UpsertHoliday");
                return BadRequest(new { success = false, message = ex.Message });
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error occurred in UpsertHoliday");
                return StatusCode(500, new { success = false, message = "An error occurred while processing the request" });
            }
        }

        /// <summary>
        /// Delete a holiday (soft delete)
        /// </summary>
        /// <param name="id">Holiday ID to delete</param>
        /// <returns>Success status</returns>
        [HttpGet("DeleteHoliday")]
        public async Task<IActionResult> DeleteHoliday([FromQuery] int id)
        {
            try
            {
                if (id <= 0)
                {
                    return BadRequest(new { success = false, message = "Invalid holiday ID" });
                }

                var result = await _holidayService.DeleteHolidayAsync(id);
                return StatusCode((int)result.Code, new
                {
                    Status = result.Status,
                    Message = result.Message
                });
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error occurred in DeleteHoliday for ID: {Id}", id);
                return StatusCode(500, new { success = false, message = "An error occurred while processing the request" });
            }
        }

        /// <summary>
        /// Get all holidays with optional filters
        /// </summary>
        /// <param name="storeCodeOrGroupName">Optional filter for StoreCode or GroupName</param>
        /// <param name="month">Optional filter for month (1-12)</param>
        /// <returns>List of holidays</returns>
        [HttpGet("all")]
        public async Task<IActionResult> GetAllHolidays([FromQuery] string storeCodeOrGroupName = null, [FromQuery] int? month = null)
        {
            try
            {
                var holidays = await _holidayService.GetAllHolidaysAsync(storeCodeOrGroupName, month);
                return StatusCode((int)holidays.Code, new
                {
                    Status = holidays.Status,
                    Message = holidays.Message,
                    Data = holidays.Data
                });
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error occurred in GetAllHolidays");
                return StatusCode(500, new { success = false, message = "An error occurred while processing the request" });
            }
        }

        /// <summary>
        /// Upload holidays from Excel file
        /// </summary>
        /// <param name="file">Excel file with LocationTypeName, LocationValue, HolidayName, and HolidayDate columns</param>
        /// <returns>Upload result</returns>
        [HttpPost("upload")]
        public async Task<IActionResult> UploadHolidays([FromForm] IFormFile file)
        {
            try
            {
                if (file == null)
                {
                    return BadRequest(new { success = false, message = "No file uploaded" });
                }

                // Validate file extension
                var allowedExtensions = new[] { ".xlsx", ".xls" };
                var fileExtension = System.IO.Path.GetExtension(file.FileName).ToLowerInvariant();
                if (!Array.Exists(allowedExtensions, ext => ext == fileExtension))
                {
                    return BadRequest(new { success = false, message = "Only Excel files (.xlsx, .xls) are allowed" });
                }

                var result = await _holidayService.UploadHolidaysAsync(file);
                return StatusCode((int)result.Code, new
                {
                    Status = result.Status,
                    Message = result.Message,
                    Data = result.Data
                });
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error occurred in UploadHolidays");
                return StatusCode(500, new { success = false, message = "An error occurred while processing the request" });
            }
        }
    }
}
