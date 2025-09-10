using ClosedXML.Excel;
using HRMSAPI.Data;
using HRMSAPI.DTO;
using HRMSAPI.Interfaces;
using Microsoft.AspNetCore.Http;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Roomsy.DTOS.GenericsResponses;
using System;
using System.Collections.Generic;
using System.Data;
using System.Data.Common;
using System.Globalization;
using System.Linq;
using System.Threading.Tasks;

namespace HRMSAPI.Implementation
{
    public class SalaryRecalculateRepository : ISalaryRecalculate
    {
        private readonly HRMSContext _context;

        public SalaryRecalculateRepository(HRMSContext context)
        {
            _context = context;
        }

        public async Task<ExecuteAndReponse> SalaryRecalculate(SalaryRecalculateDto obj)
        {
            try
            {
                // 1. Validate ECodes
                if (string.IsNullOrWhiteSpace(obj.ECodes))
                {
                    return new ExecuteAndReponse
                    {
                        Status = false,
                        Message = "Ecodes cannot be empty."
                    };
                }

                // 2. Validate Month format (MMM-YY)
                if (!DateTime.TryParseExact(obj.Month, "MMM-yy", CultureInfo.InvariantCulture, DateTimeStyles.None, out _))
                {
                    return new ExecuteAndReponse
                    {
                        Status = false,
                        Message = "Month must be in format MMM-YY (e.g., Jul-25)."
                    };
                }

                // Execute stored procedure
                var ecodeList = obj.ECodes
            .Split(',', StringSplitOptions.RemoveEmptyEntries)
            .Select(e => e.Trim())
            .ToList();

                if (ecodeList.Count == 0)
                {
                    return new ExecuteAndReponse
                    {
                        Status = false,
                        Message = "No valid ECodes found."
                    };
                }

                // Call procedure for each ECode
                foreach (var ecode in ecodeList)
                {
                    await _context.GetProcedures()
                        .prc_runecode_iterate_wrapper_PT_LWFAsync(ecode, obj.Month);
                }

                return new ExecuteAndReponse
                {
                    Status = true,
                    Message = "Executed Successfully."
                };
            }
            catch (Exception ex)
            {
                return new ExecuteAndReponse
                {
                    Status = false,
                    Message = ex.Message,
                };
            }
        }
    }
}