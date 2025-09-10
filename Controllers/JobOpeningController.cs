using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using HRMSAPI.Interfaces;
using System.Collections.Generic;
using System.Threading.Tasks;

namespace HRMSAPI.Controllers
{
    [Route("api/[controller]")]
    [ApiController]
    public class JobOpeningController : ControllerBase
    {
        private readonly IJobOpeningService _jobOpeningService;

        public JobOpeningController(IJobOpeningService jobOpeningService)
        {
            _jobOpeningService = jobOpeningService;
        }

        [HttpGet]
        public async Task<ActionResult<List<JobOpeningDto>>> GetJobOpenings(string? searchText = null)
        {
            var jobOpenings = await _jobOpeningService.GetJobOpeningsAsync(searchText);
            return Ok(jobOpenings);
        }

    }
}


