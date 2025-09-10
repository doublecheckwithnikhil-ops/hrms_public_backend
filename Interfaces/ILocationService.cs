using System.Threading.Tasks;
using Microsoft.AspNetCore.Http;
using Roomsy.DTOS.GenericsResponses;

namespace HRMSAPI.Interfaces
{
    public interface ILocationService
    {
        Task<FetchAndResponse> UploadLocationsExcelAsync(IFormFile file);
        Task<FetchAndResponse> getAllLocation();
    }
} 