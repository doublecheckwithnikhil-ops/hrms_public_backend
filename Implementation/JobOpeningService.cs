namespace HRMSAPI.Implementation
{
    using HRMSAPI.Data;
    using HRMSAPI.Interfaces;
    using Microsoft.Data.SqlClient;
    using Microsoft.EntityFrameworkCore;
    using System.Collections.Generic;
    using System.Data;
    using System.Linq;
    using System.Threading.Tasks;

    public class JobOpeningService : IJobOpeningService
    {
        private readonly HRMSContext _context;

        public JobOpeningService(HRMSContext context)
        {
            _context = context;
        }

        //public async Task<List<JobOpeningDto>> GetJobOpeningsAsync(string? searchText)
        //{
        //    var query = _context.tblStoreBudgets
        //        .Include(sb => sb.Designation)
        //        .Include(sb => sb.StoreLocations)
        //        .Select(sb => new JobOpeningDto
        //        {
        //            StoreBudgetId = sb.StoreBudgetId,
        //            DesignationName = sb.Designation.DesignationName,
        //            DesignationId = sb.DesignationId,
        //            LocationId = (int)sb.StoreLocations.LocationId,
        //            LocationName = _context.tblLocations
        //                .Where(a => a.LocationId == sb.StoreLocations.LocationId)
        //                .Select(a => a.LocationName)
        //                .FirstOrDefault(),
        //            BudgetManpowerCount = sb.BudgetManpowerCount,
        //            BudgetAmount = sb.BudgetAmount,
        //            KeyResponsibility = sb.Designation.JDs.FirstOrDefault().KeyResponsibility,
        //            KeySkill = sb.Designation.JDs.FirstOrDefault().KeySkills
        //        });

        //    if (!string.IsNullOrWhiteSpace(searchText))
        //    {
        //        searchText = searchText.ToLower();

        //    }

        //    return await query.ToListAsync();
        //}
        public async Task<List<JobOpeningDto>> GetJobOpeningsAsync(string? searchText)
        {
            var result = new List<JobOpeningDto>();

            try
            {
                using (var connection = _context.Database.GetDbConnection())
                {
                    await connection.OpenAsync();

                    using (var command = connection.CreateCommand())
                    {
                        command.CommandText = "sp_GetJobOpenings";
                        command.CommandType = CommandType.StoredProcedure;
                        command.Parameters.Add(new SqlParameter("@SearchText",
                            string.IsNullOrWhiteSpace(searchText) ? DBNull.Value : (object)searchText));

                        using (var reader = await command.ExecuteReaderAsync())
                        {
                            while (await reader.ReadAsync())
                            {
                                result.Add(new JobOpeningDto
                                {
                                    StoreBudgetId = reader.IsDBNull(reader.GetOrdinal("StoreBudgetId"))
                                        ? (int?)null : reader.GetInt32(reader.GetOrdinal("StoreBudgetId")),

                                    DesignationName = reader.IsDBNull(reader.GetOrdinal("DesignationName"))
                                        ? null : reader.GetString(reader.GetOrdinal("DesignationName")),

                                    DesignationId = reader.IsDBNull(reader.GetOrdinal("DesignationId"))
                                        ? (int?)null : reader.GetInt32(reader.GetOrdinal("DesignationId")),

                                    LocationId = reader.IsDBNull(reader.GetOrdinal("LocationId"))
                                        ? (int?)null : reader.GetInt32(reader.GetOrdinal("LocationId")),

                                    LocationName = reader.IsDBNull(reader.GetOrdinal("LocationName"))
                                        ? null : reader.GetString(reader.GetOrdinal("LocationName")),

                                    BudgetManpowerCount = reader.IsDBNull(reader.GetOrdinal("BudgetManpowerCount"))
                                        ? (int?)null : reader.GetInt32(reader.GetOrdinal("BudgetManpowerCount")),

                                    BudgetAmount = reader.IsDBNull(reader.GetOrdinal("BudgetAmount"))
                                        ? (decimal?)null : reader.GetDecimal(reader.GetOrdinal("BudgetAmount")),

                                    KeyResponsibility = reader.IsDBNull(reader.GetOrdinal("KeyResponsibility"))
                                        ? null : reader.GetString(reader.GetOrdinal("KeyResponsibility")),

                                    KeySkill = reader.IsDBNull(reader.GetOrdinal("KeySkills"))
                                        ? null : reader.GetString(reader.GetOrdinal("KeySkills"))
                                });
                            }
                        }
                    }
                }
            }
            catch (SqlException ex)
            {
                Console.Error.WriteLine($"SQL Error: {ex.Message}");
                throw;
            }
            catch (Exception ex)
            {
                Console.Error.WriteLine($"Unexpected Error: {ex.Message}");
                throw;
            }

            return result;
        }

    }
}
