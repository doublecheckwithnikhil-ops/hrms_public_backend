using ClosedXML.Excel;
using HRMSAPI.Data;
using HRMSAPI.DTO;
using HRMSAPI.Interfaces;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Roomsy.DTOS.GenericsResponses;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Threading.Tasks;

namespace HRMSAPI.Implementation
{
    public class HolidayMasterService : IHolidayMasterService
    {
        private readonly HRMSContext _context;
        private readonly ILogger<HolidayMasterService> _logger;

        public HolidayMasterService(HRMSContext context, ILogger<HolidayMasterService> logger)
        {
            _context = context ?? throw new ArgumentNullException(nameof(context));
            _logger = logger ?? throw new ArgumentNullException(nameof(logger));
        }

        public async Task<ExecuteAndReponse> UpsertHolidayAsync(HolidayMasterUpsertDto holidayDto)
        {
            if (holidayDto == null)
            {
                return new ExecuteAndReponse
                {
                    Status = false,
                    Message = "Holiday data is required.",
                    Code = HttpStatusCode.BadRequest
                };
            }

            try
            {
                // Validate required fields
                if (string.IsNullOrWhiteSpace(holidayDto.HolidayName) || !holidayDto.HolidayDate.HasValue)
                {
                    return new ExecuteAndReponse
                    {
                        Status = false,
                        Message = "HolidayName and HolidayDate are required.",
                        Code = HttpStatusCode.BadRequest
                    };
                }

                // Check if holiday already exists (same name and date)
                var existingHoliday = await _context.HolidayMasters.AsNoTracking().AsQueryable()
                    .FirstOrDefaultAsync(h => h.HolidayName == holidayDto.HolidayName && 
                                            h.HolidayDate == holidayDto.HolidayDate && 
                                            !h.IsDeleted.Value);

                if (existingHoliday != null)
                {
                    return new ExecuteAndReponse
                    {
                        Status = false,
                        Message = $"Holiday '{holidayDto.HolidayName}' on {holidayDto.HolidayDate.Value:dd/MM/yyyy} already exists.",
                        Code = HttpStatusCode.BadRequest
                    };
                }

                // Validate LocationType if provided
                if (holidayDto.LocationType.HasValue)
                {
                    var locationTypeExists = await _context.LocationTypeMasters.AsNoTracking().AsQueryable()
                        .AnyAsync(lt => lt.Id == holidayDto.LocationType && !lt.IsDeleted.Value);
                    
                    if (!locationTypeExists)
                    {
                        return new ExecuteAndReponse
                        {
                            Status = false,
                            Message = $"LocationType  not found.",
                            Code = HttpStatusCode.BadRequest
                        };
                    }
                }

                // Validate LocationValue if provided
                if (!string.IsNullOrWhiteSpace(holidayDto.LocationValue))
                {
                    if (holidayDto.LocationType.HasValue)
                    {
                        // Check if LocationValue exists based on LocationType
                        bool locationValueExists = false;
                        
                        if (holidayDto.LocationType == 2) // Assuming 2 is for Group
                        {
                            locationValueExists = await _context.GroupMasters.AsNoTracking().AsQueryable()
                                .AnyAsync(g => g.GroupName == holidayDto.LocationValue && !g.IsDeleted.Value);
                        }
                        else if (holidayDto.LocationType == 1) // Assuming 1 is for Store
                        {
                            locationValueExists = await _context.tblLocations.AsNoTracking().AsQueryable()
                                .AnyAsync(s => s.LocationId.ToString() == holidayDto.LocationValue && s.IsActive.Value);
                        }

                        if (!locationValueExists)
                        {
                            return new ExecuteAndReponse
                            {
                                Status = false,
                                Message = $"LocationValue '{holidayDto.LocationValue}' not found for the specified LocationType.",
                                Code = HttpStatusCode.BadRequest
                            };
                        }
                    }
                }

                var holiday = new HolidayMaster
                {
                    LocationType = holidayDto.LocationType,
                    LocationValue = holidayDto.LocationValue,
                    HolidayName = holidayDto.HolidayName,
                    HolidayDate = holidayDto.HolidayDate.Value,
                    IsActive = true,
                    IsDeleted = false,
                    CreatedBy = "System",
                    CreatedOn = DateTime.UtcNow,
                  
                };

                await _context.HolidayMasters.AddAsync(holiday);
                await _context.SaveChangesAsync();

                _logger.LogInformation("Holiday '{HolidayName}' created successfully with ID: {Id}", holiday.HolidayName, holiday.Id);

                return new ExecuteAndReponse
                {
                    Status = true,
                    Message = "Holiday created successfully",
                    Code = HttpStatusCode.OK
                };
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error occurred while creating holiday");
                return new ExecuteAndReponse
                {
                    Status = false,
                    Message = ex.Message,
                    Code = HttpStatusCode.BadRequest
                };
            }
        }

        public async Task<ExecuteAndReponse> DeleteHolidayAsync(int id)
        {
            if (id <= 0)
            {
                return new ExecuteAndReponse
                {
                    Status = false,
                    Message = "Invalid holiday ID.",
                    Code = HttpStatusCode.BadRequest
                };
            }

            try
            {
                var holiday = await _context.HolidayMasters
                    .FirstOrDefaultAsync(row => row.Id == id);
                
                if (holiday == null)
                {
                    _logger.LogWarning("Holiday with ID {Id} not found for deletion", id);
                    return new ExecuteAndReponse
                    {
                        Status = false,
                        Message = "Holiday not found for deletion",
                        Code = HttpStatusCode.BadRequest
                    };
                }

                // Soft delete
                holiday.IsDeleted = true;
                holiday.IsActive = false;
                holiday.UpdatedBy = "System";
                holiday.UpdatedOn = DateTime.UtcNow;

                await _context.SaveChangesAsync();
                _logger.LogInformation("Holiday with ID {Id} deleted successfully", id);

                return new ExecuteAndReponse
                {
                    Status = true,
                    Message = "Holiday deleted successfully",
                    Code = HttpStatusCode.OK
                };
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error occurred while deleting holiday with ID: {Id}", id);
                return new ExecuteAndReponse
                {
                    Status = false,
                    Message = ex.Message,
                    Code = HttpStatusCode.BadRequest
                };
            }
        }

        public async Task<FetchAndResponse> GetAllHolidaysAsync(string storeCodeOrGroupName = null, int? month = null)
        {
            try
            {
                var holidays = await _context.GetProcedures().GetHolidaysAsync(storeCodeOrGroupName,month);

                if (holidays == null || !holidays.Any())
                {
                    return new FetchAndResponse
                    {
                        Status = false,
                        Message = "No holidays found",
                        Code = HttpStatusCode.BadRequest,
                        Data = null
                    };
                }

                _logger.LogInformation("Retrieved {Count} holidays", holidays.Count);
                return new FetchAndResponse
                {
                    Status = true,
                    Message = "Holidays fetched successfully",
                    Data = holidays,
                    Code = HttpStatusCode.OK
                };
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error occurred while retrieving holidays");
                return new FetchAndResponse
                {
                    Status = false,
                    Message = ex.Message,
                    Code = HttpStatusCode.BadRequest,
                    Data = null
                };
            }
        }

        public async Task<FetchAndResponse> UploadHolidaysAsync(IFormFile file)
        {
            var expectedHeaders = new[] { "LocationTypeName", "LocationValue", "HolidayName", "HolidayDate" };
            
            if (file == null || file.Length == 0)
                return new FetchAndResponse
                {
                    Status = false,
                    Message = "No file uploaded",
                    Code = HttpStatusCode.BadRequest,
                    Data = null
                };

            try
            {
                using var stream = file.OpenReadStream();
                using var workbook = new XLWorkbook(stream);
                var worksheet = workbook.Worksheet(1);

                // Validate headers
                for (int i = 0; i < expectedHeaders.Length; i++)
                {
                    var cellValue = worksheet.Cell(1, i + 1).GetValue<string>()?.Trim();
                    if (!string.Equals(cellValue, expectedHeaders[i], StringComparison.OrdinalIgnoreCase))
                        return new FetchAndResponse
                        {
                            Status = false,
                            Message = $"Header mismatch at column {i + 1}: Expected '{expectedHeaders[i]}', found '{cellValue}'",
                            Code = HttpStatusCode.BadRequest,
                            Data = null
                        };
                }

                if (worksheet.Row(1).CellsUsed().Count() != expectedHeaders.Length)
                    return new FetchAndResponse
                    {
                        Status = false,
                        Message = "Header count mismatch",
                        Code = HttpStatusCode.BadRequest,
                        Data = null
                    };

                var rows = worksheet.RowsUsed().Skip(1).ToList();
                var uploadData = new List<HolidayMasterUploadDto>();

                // Parse Excel data
                foreach (var row in rows)
                {
                    var locationTypeName = row.Cell(1).GetValue<string>()?.Trim();
                    var locationValue = row.Cell(2).GetValue<string>()?.Trim();
                    var holidayName = row.Cell(3).GetValue<string>()?.Trim();
                    var holidayDateStr = row.Cell(4).GetValue<string>()?.Trim();

                    if (!string.IsNullOrEmpty(locationTypeName) && !string.IsNullOrEmpty(holidayName) && !string.IsNullOrEmpty(holidayDateStr))
                    {
                        if (DateTime.TryParse(holidayDateStr, out DateTime holidayDate))
                        {
                            uploadData.Add(new HolidayMasterUploadDto
                            {
                                LocationTypeName = locationTypeName,
                                LocationValue = locationValue,
                                HolidayName = holidayName,
                                HolidayDate = holidayDate
                            });
                        }
                    }
                }

                if (!uploadData.Any())
                    return new FetchAndResponse
                    {
                        Status = false,
                        Message = "No valid data found in Excel",
                        Code = HttpStatusCode.BadRequest,
                        Data = null
                    };

                // Get all valid location type names
                var validLocationTypes = await _context.LocationTypeMasters.AsNoTracking().AsQueryable()
                    .Where(lt => !lt.IsDeleted.Value)
                    .ToDictionaryAsync(lt => lt.LocationTypeName.ToLower(), lt => lt.Id);

                var validGroup = await _context.GroupMasters.AsNoTracking().AsQueryable()
                    .Where(lt => !lt.IsDeleted.Value)
                    .ToDictionaryAsync(lt => lt.GroupName.ToLower(), lt => lt.Id);
                var validLocation = await _context.tblLocations.AsNoTracking().AsQueryable()
                    .Where(lt => lt.IsActive.Value)
                    .ToDictionaryAsync(lt => lt.STCode.ToLower(), lt => lt.LocationId);



                // Validate location type names
                var invalidLocationTypes = uploadData.Where(d => !validLocationTypes.ContainsKey(d.LocationTypeName.ToLower()))
                    .Select(d => d.LocationTypeName)
                    .Distinct()
                    .ToList();

                if (invalidLocationTypes.Any())
                {
                    var validLocationTypeNames = string.Join(", ", validLocationTypes.Keys);
                    return new FetchAndResponse
                    {
                        Status = false,
                        Message = $"Invalid location type names found: {string.Join(", ", invalidLocationTypes)}. Valid types are: {validLocationTypeNames}",
                        Code = HttpStatusCode.BadRequest,
                        Data = null
                    };
                }

                // Validate location values and check for duplicate holidays
                var duplicateHolidays = new List<string>();
                var invalidLocationValues = new List<string>();

                foreach (var data in uploadData)
                {
                    var locationTypeId = validLocationTypes[data.LocationTypeName.ToLower()];

                    // Check if location value exists
                    bool locationValueExists = false;
                    if (locationTypeId == 2) // Group
                    {
                        locationValueExists = validGroup.Keys.AsEnumerable()
                            .Any(g => g == data.LocationValue.ToLower());


                        //locationValueExists = await _context.GroupMasters.AsNoTracking().AsQueryable()
                        //    .AnyAsync(g => g.GroupName == data.LocationValue && !g.IsDeleted.Value);

                    }
                    else if (locationTypeId == 1) // Store
                    {
                        locationValueExists = validLocation.Keys.AsEnumerable()
                            .Any(g => g == data.LocationValue.ToLower());
                        //locationValueExists = await _context.tblLocations.AsNoTracking().AsQueryable()
                        //    .AnyAsync(s => s.STCode == data.LocationValue && s.IsActive.Value);

                    }

                    if (!locationValueExists)
                    {
                        invalidLocationValues.Add($"{data.LocationValue} (Type: {data.LocationTypeName})");
                    }
                    if (!validLocation.ContainsKey(data.LocationValue.ToLower()) && !validGroup.ContainsKey(data.LocationValue.ToLower())) {
                        throw new Exception($"No Location with name : {data.LocationTypeName} exists");
                    }
                    int id = 0;
                    if (validLocation.ContainsKey(data.LocationValue.ToLower()))
                        id = validLocation[data.LocationValue.ToLower()];

                    if (validGroup.ContainsKey(data.LocationValue.ToLower()))
                        id = validGroup[data.LocationValue.ToLower()];
                            // Check for duplicate holiday (same name and date)
                            var duplicateExists = await _context.HolidayMasters.AsNoTracking().AsQueryable()
                        .AnyAsync(h => h.HolidayName == data.HolidayName &&
                                      h.HolidayDate == data.HolidayDate &&
                                      h.LocationType == validLocationTypes[data.LocationTypeName.ToLower()] &&
                                      (h.LocationValue == id.ToString()) &&
                                      !h.IsDeleted.Value);

                    if (duplicateExists)
                    {
                        duplicateHolidays.Add($"{data.HolidayName} on {data.HolidayDate.Value:dd/MM/yyyy}");
                    }
                }

                if (invalidLocationValues.Any())
                {
                    return new FetchAndResponse
                    {
                        Status = false,
                        Message = $"Invalid location values found: {string.Join(", ", invalidLocationValues)}",
                        Code = HttpStatusCode.BadRequest,
                        Data = null
                    };
                }

                if (duplicateHolidays.Any())
                {
                    return new FetchAndResponse
                    {
                        Status = false,
                        Message = $"Duplicate holidays found: {string.Join(", ", duplicateHolidays)}",
                        Code = HttpStatusCode.BadRequest,
                        Data = null
                    };
                }

                // Process upload data
                var newHolidays = new List<HolidayMaster>();
                foreach (var data in uploadData)
                {
                    var locationTypeId = validLocationTypes[data.LocationTypeName.ToLower()];
                    int locationValueId = 0;
                    if (locationTypeId == 1) {
                        locationValueId = validLocation[data.LocationValue.ToLower()];
                    }
                    else if (locationTypeId == 2) {
                        locationValueId = validGroup[data.LocationValue.ToLower()];
                    }

                    if (locationValueId > 0)
                    {
                        newHolidays.Add(new HolidayMaster
                        {
                            LocationType = locationTypeId,
                            LocationValue = locationValueId.ToString(),
                            HolidayName = data.HolidayName,
                            HolidayDate = data.HolidayDate.Value,
                            IsActive = true,
                            IsDeleted = false,
                            CreatedBy = "System",
                            CreatedOn = DateTime.UtcNow,
                            UpdatedBy = "System",
                            UpdatedOn = DateTime.UtcNow
                        });
                    }
                }

                await _context.HolidayMasters.AddRangeAsync(newHolidays);
                await _context.SaveChangesAsync();

                _logger.LogInformation("Successfully uploaded {Count} holidays", newHolidays.Count);

                return new FetchAndResponse
                {
                    Status = true,
                    Message = $"Successfully uploaded {newHolidays.Count} holidays",
                    Data = newHolidays,
                    Code = HttpStatusCode.OK
                };
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error occurred while uploading holidays");
                return new FetchAndResponse
                {
                    Status = false,
                    Message = ex.Message,
                    Code = HttpStatusCode.BadRequest,
                    Data = null
                };
            }
        }
    }
}
