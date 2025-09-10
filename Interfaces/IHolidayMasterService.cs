using HRMSAPI.DTO;
using Microsoft.AspNetCore.Http;
using Roomsy.DTOS.GenericsResponses;
using System.Threading.Tasks;

namespace HRMSAPI.Interfaces
{
    public interface IHolidayMasterService
    {
        Task<ExecuteAndReponse> UpsertHolidayAsync(HolidayMasterUpsertDto holidayDto);
        Task<ExecuteAndReponse> DeleteHolidayAsync(int id);
        Task<FetchAndResponse> GetAllHolidaysAsync(string storeCodeOrGroupName = null, int? month = null);
        Task<FetchAndResponse> UploadHolidaysAsync(IFormFile file);
    }
}
