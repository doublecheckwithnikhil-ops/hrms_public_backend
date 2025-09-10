using HRMSAPI.DTO;
using HRMSAPI.Models;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Data.SqlClient;
using static HRMSAPI.Implementation.EmpAttendanceService;

namespace HRMSAPI.Interfaces
{
    public interface IEmpAttendanceService
    {
        Task FetchAndSaveAttendanceAsync();
        Task FetchAndSavePunchesAsync(CancellationToken cancellationToken = default);
        Task<List<AttendanceFetchDto>> FetchAttendance(int month, int year, string? ecode);
       
        Task<int> CreateAttendanceRequestAsync(AttendanceRegularizationRequestDto requestDto, JwtLoginDetailDto loginDetail, string? fileUrl);

        Task<List<PunchFetchDto>> FetchPunchesRange(DateTime fromDate, DateTime toDate, string? ecode);
        Task<PagedResult<AttendanceRegularizationRequestDto>> GetRegularizationRequestsAsync(
      long managerId,
      string role,
      int statusId = 0, // New parameter with default value 0
      int pageNumber = 1,
      int pageSize = 10,
      string? searchTerm = null);
        Task<bool> UpdateAttendanceRequestStatusAsync(int requestId, UpdateAttendanceRequestDto updateDto, string updatedBy);
        Task<List<AttendanceRegularizationRequestDto>> GetRegularizationRequestsSelfAsync(long EmployeeId);
    }
}
