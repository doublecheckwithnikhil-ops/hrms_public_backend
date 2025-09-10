using HRMSAPI.DTO;
using System.Collections.Generic;

namespace HRMSAPI.Interfaces
{

    public interface IEmployeeSeparationService
    {
        Task<bool> CreateEmployeeSeparationAsync(EmployeeSeparationDto model);
        Task<List<EmployeeSeparationResponseDto>> GetEmployeeSeparationsAsync(long empId);
        Task<(List<EmployeeSeparationResponseDto> PaginatedResignations, int TotalCount)> GetResignationsByManagerAsync(long? managerId, int pageNumber, int pageSize, string searchTerm);
        Task<bool> ProcessSeparationActionAsync(int employeeSeprationId, long userId, string actionType, string remarks, string role);

        Task<EmployeeSeparationResponseSDto> GetEmployeeSeparationByIdAsync(int separationId);
    }
}
   
    

