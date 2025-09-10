using HRMSAPI.DTO;
using HRMSAPI.Interfaces;
using Microsoft.AspNetCore.Mvc;
using Roomsy.DTOS.GenericsResponses;
using System.Text.RegularExpressions;
using System.Threading.Tasks;

namespace HRMSAPI.Controllers
{
    [Route("api/[controller]")]
    [ApiController]
    public class SalaryRecalculateController : ControllerBase
    {
        private readonly ISalaryRecalculate _salaryRecalculateService;

        public SalaryRecalculateController(ISalaryRecalculate salaryRecalculateService)
        {
            _salaryRecalculateService = salaryRecalculateService;
        }

        [HttpPost("recalculate")]
        public async Task<IActionResult> Recalculate([FromBody] SalaryRecalculateDto obj)
        {
            // ✅ Validate ECodes
            if (string.IsNullOrWhiteSpace(obj.ECodes))
            {
                return BadRequest(new ExecuteAndReponse
                {
                    Status = false,
                    Message = "ECodes are required."
                });
            }

            // ✅ Validate Month format (MMM-YY)
            if (string.IsNullOrWhiteSpace(obj.Month) ||
                !Regex.IsMatch(obj.Month, @"^[A-Z][a-z]{2}-\d{2}$"))
            {
                return BadRequest(new ExecuteAndReponse
                {
                    Status = false,
                    Message = "Month format must be 'MMM-YY' (e.g., Jul-25)."
                });
            }

            // ✅ Call the service
            var result = await _salaryRecalculateService.SalaryRecalculate(obj);

            if (result.Status)
                return Ok(result);

            return StatusCode(500, result);
        }
    }
}
