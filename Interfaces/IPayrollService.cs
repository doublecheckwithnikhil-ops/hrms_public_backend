using HRMSAPI.DTO;
using Microsoft.AspNetCore.Http;
using System.Collections.Generic;
using System.Threading.Tasks;

namespace HRMSAPI.Interfaces
{
    public interface IPayrollService
    {
        Task<(List<EmployeePayrollDTO> Records, int TotalRecords)> GetPayrollRecordsAsync(
     string? searchTerm = null,
     string? ecode = null,
     long? employeeId = null,
     string? location = null,
     int page = 1,
     int pageSize = 10,
     bool fetchAll = false);

        Task<(bool Success, string Message)> UploadPayrollDataAsync(IFormFile file, string createdBy);
        Task<PayrollSummaryResponseDto> GetPayrollSummaryAsync(DateTime startDate, DateTime endDate, int pageNumber, int pageSize);
    }
}