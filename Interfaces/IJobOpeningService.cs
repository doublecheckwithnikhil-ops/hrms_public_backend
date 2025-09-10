using DocumentFormat.OpenXml.Office2010.ExcelAc;
using System.Collections.Generic;

namespace HRMSAPI.Interfaces
{
   
     public interface IJobOpeningService {
        Task<List<JobOpeningDto>> GetJobOpeningsAsync(string? searchText);
    }
    
}
