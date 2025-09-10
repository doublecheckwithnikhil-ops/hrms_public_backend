using HRMSAPI.DTO;
using Roomsy.DTOS.GenericsResponses;

namespace HRMSAPI.Interfaces
{
    public interface ISalaryRecalculate
    {
        Task<ExecuteAndReponse> SalaryRecalculate(SalaryRecalculateDto obj);
    }
}
