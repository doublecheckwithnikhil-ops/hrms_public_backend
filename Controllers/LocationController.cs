using Microsoft.AspNetCore.Mvc;
using System.Threading.Tasks;
using HRMSAPI.Interfaces;
using Roomsy.DTOS.GenericsResponses;
using Microsoft.AspNetCore.Http;

namespace HRMSAPI.Controllers
{
    [ApiController]
    [Route("api/[controller]")]
    public class LocationController : ControllerBase
    {
        private readonly ILocationService _locationService;
        public LocationController(ILocationService locationService)
        {
            _locationService = locationService;
        }

        [HttpPost("UploadLocationsExcel")]
        public async Task<IActionResult> UploadLocationsExcel([FromForm] IFormFile file)
        {
            var result = await _locationService.UploadLocationsExcelAsync(file);
            return StatusCode((int)result.Code, new ApiExecuteAndReponse
            {
                Status = result.Status,
                Message = result.Message
            });
        }

        [HttpGet("GetAll")]
        public async Task<IActionResult> GetAll()
        {
            var result = await _locationService.getAllLocation();
            return StatusCode((int)result.Code, new ApiFetchAndResponse
            {
                Status = result.Status,
                Message = result.Message,
                Data = result.Data
            });
        }


    }
}