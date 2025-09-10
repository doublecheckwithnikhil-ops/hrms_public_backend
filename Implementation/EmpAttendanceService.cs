using HRMSAPI.Data;
using HRMSAPI.DTO;
using HRMSAPI.Interfaces;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using System.Data;
using System.Security.Claims;
using System.Text.Json;
using Microsoft.Extensions.Logging;
using DocumentFormat.OpenXml.Drawing.Charts;
using System.Data.Common;
using HRMSAPI.Utility;
using DocumentFormat.OpenXml.InkML;

namespace HRMSAPI.Implementation
{
    public class EmpAttendanceService : IEmpAttendanceService
    {
        private readonly HttpClient _httpClient;
        private readonly IConfiguration _configuration;
        public readonly HRMSContext _context;
        private readonly IHttpContextAccessor _httpContextAccessor;
        private readonly ILogger<EmpAttendanceService> _logger;
        private const int PageSize = 50000;
        private const string ApiUrl = "http://192.168.151.36:8001/home/Attendance_Multiple_Punches";


        public EmpAttendanceService(IHttpClientFactory httpClientFactory, IConfiguration configuration, HRMSContext context, IHttpContextAccessor httpContextAccessor, ILogger<EmpAttendanceService> logger)
        {
            _httpClient = httpClientFactory.CreateClient();
            _configuration = configuration;
            _context = context;
            _httpContextAccessor = httpContextAccessor;
            _logger = logger;
        }
    
        public async Task FetchAndSaveAttendanceAsync()
        {
            var url = "http://192.168.151.36:8001/home/last30days_Emp_punchinout_data";
            try
            {
                // Fetch data from API
                var response = await _httpClient.GetAsync(url);
                if (!response.IsSuccessStatusCode)
                {
                    _logger.LogError("Failed to fetch attendance data. Status: {StatusCode}", response.StatusCode);
                    return;
                }

                var content = await response.Content.ReadAsStringAsync();
                var data = JsonSerializer.Deserialize<List<EmpAttendanceDto>>(content, new JsonSerializerOptions
                {
                    PropertyNameCaseInsensitive = true
                });

                if (data == null || !data.Any())
                {
                    _logger.LogWarning("No attendance data received from API.");
                    return;
                }

                // Log duplicates for debugging
                var duplicates = data
                    .GroupBy(x => new { x.EmpCode, x.AttendanceDate.Date })
                    .Where(g => g.Count() > 1)
                    .Select(g => new { g.Key.EmpCode, g.Key.Date, Count = g.Count() })
                    .ToList();

                if (duplicates.Any())
                {
                    _logger.LogWarning("Found {DuplicateCount} duplicate attendance records: {Duplicates}", duplicates.Count, JsonSerializer.Serialize(duplicates));
                }

                // Prepare DataTable for SqlBulkCopy
                var dt = new System.Data.DataTable();
                dt.Columns.Add("EmpCode", typeof(string));
                dt.Columns.Add("AttendanceDate", typeof(DateTime));
                dt.Columns.Add("PunchIn", typeof(TimeSpan));
                dt.Columns.Add("PunchOut", typeof(TimeSpan));
                dt.Columns.Add("CreatedBy", typeof(string));
                dt.Columns.Add("CreatedOn", typeof(DateTime));
                dt.Columns.Add("LastUpdatedBy", typeof(string));

                foreach (var record in data)
                {
                    try
                    {
                        dt.Rows.Add(
                            record.EmpCode,
                            record.AttendanceDate.Date,
                            TimeSpan.Parse(record.PunchIn),
                            TimeSpan.Parse(record.PunchOut),
                            "System",
                            DateTime.UtcNow,
                            "System"
                        );
                    }
                    catch (FormatException ex)
                    {
                        _logger.LogError("Invalid time format for EmpCode: {EmpCode}, AttendanceDate: {Date}, PunchIn: {PunchIn}, PunchOut: {PunchOut}. Error: {Message}",
                            record.EmpCode, record.AttendanceDate, record.PunchIn, record.PunchOut, ex.Message);
                        continue;
                    }
                }

                if (dt.Rows.Count == 0)
                {
                    _logger.LogWarning("No valid records to insert after processing.");
                    return;
                }

                // Insert into staging table
                var connStr = _configuration.GetConnectionString("DefaultConnection");
                using var conn = new SqlConnection(connStr);
                await conn.OpenAsync();

                // Log contents of TempEmpAttendance for debugging
                using (var checkCmd = new SqlCommand("SELECT EmpCode, AttendanceDate, COUNT(*) AS Count FROM TempEmpAttendance GROUP BY EmpCode, AttendanceDate HAVING COUNT(*) > 1", conn))
                {
                    using var reader = await checkCmd.ExecuteReaderAsync();
                    while (await reader.ReadAsync())
                    {
                        _logger.LogWarning("Duplicate in TempEmpAttendance: EmpCode={EmpCode}, AttendanceDate={Date}, Count={Count}",
                            reader["EmpCode"], reader["AttendanceDate"], reader["Count"]);
                    }
                }

                using (var bulkCopy = new SqlBulkCopy(conn))
                {
                    bulkCopy.DestinationTableName = "dbo.TempEmpAttendance";
                    bulkCopy.WriteToServer(dt);
                }

                // Execute MERGE statement with aggregation to handle duplicates
                using var cmd = new SqlCommand(@"
            MERGE INTO tblEmpAttendance AS target
            USING (
                SELECT 
                    EmpCode, 
                    AttendanceDate, 
                    MIN(PunchIn) AS PunchIn, 
                    MAX(PunchOut) AS PunchOut, 
                    MAX(CreatedBy) AS CreatedBy, 
                    MAX(CreatedOn) AS CreatedOn, 
                    MAX(LastUpdatedBy) AS LastUpdatedBy
                FROM TempEmpAttendance
                GROUP BY EmpCode, AttendanceDate
            ) AS source
            ON target.EmpCode = source.EmpCode AND target.AttendanceDate = source.AttendanceDate
            WHEN MATCHED AND (target.PunchOut IS NULL OR target.PunchOut <> source.PunchOut) THEN
                UPDATE SET 
                    target.PunchOut = source.PunchOut,
                    target.LastUpdatedBy = source.LastUpdatedBy
            WHEN NOT MATCHED THEN
                INSERT (EmpCode, AttendanceDate, PunchIn, PunchOut, CreatedBy, CreatedOn, LastUpdatedBy)
                VALUES (source.EmpCode, source.AttendanceDate, source.PunchIn, source.PunchOut, 
                        source.CreatedBy, source.CreatedOn, source.LastUpdatedBy);

            -- Clean up staging table
            TRUNCATE TABLE TempEmpAttendance;
        ", conn);

                await cmd.ExecuteNonQueryAsync();
            }
            catch (SqlException ex) when (ex.Number == 8672) // MERGE conflict
            {
                _logger.LogError("MERGE conflict: {Message}. Check TempEmpAttendance for duplicates.", ex.Message);
                throw;
            }
            catch (Exception ex)
            {
                _logger.LogError("Error in FetchAndSaveAttendanceAsync: {Message}", ex.Message);
                throw;
            }
        }

        public async Task<List<AttendanceFetchDto>> FetchAttendance(int month, int year, string ecode)
        {
            List<AttendanceFetchDto> attendances = new();

            DateTime fromDate = new(year, month, 1);
            DateTime toDate = fromDate.AddMonths(1).AddDays(-1);

            await using var connection = _context.Database.GetDbConnection();
            await connection.OpenAsync();

            await using var command = connection.CreateCommand();
            command.CommandText = "SELECT * FROM fn_GetMonthlyPunchesRange_productionnewnick(@FromDate, @ToDate, @ECode)";
            command.CommandType = CommandType.Text;

            var fromDateParam = command.CreateParameter();
            fromDateParam.ParameterName = "@FromDate";
            fromDateParam.DbType = DbType.Date;
            fromDateParam.Value = fromDate;
            command.Parameters.Add(fromDateParam);

            var toDateParam = command.CreateParameter();
            toDateParam.ParameterName = "@ToDate";
            toDateParam.DbType = DbType.Date;
            toDateParam.Value = toDate;
            command.Parameters.Add(toDateParam);

            var ecodeParam = command.CreateParameter();
            ecodeParam.ParameterName = "@ECode";
            ecodeParam.DbType = DbType.String;
            ecodeParam.Value = string.IsNullOrEmpty(ecode) ? DBNull.Value : ecode;
            command.Parameters.Add(ecodeParam);

            await using var reader = await command.ExecuteReaderAsync();

            while (await reader.ReadAsync())
            {
                attendances.Add(new AttendanceFetchDto
                {
                    EmpAttendanceId = HRMSAPI.Utility.DataReaderExtensions.IsDBNull(reader, "EmpAttendanceId")
                        ? 0
                        : Convert.ToInt32(reader["EmpAttendanceId"]),

                    EmployeeId = HRMSAPI.Utility.DataReaderExtensions.IsDBNull(reader, "EmployeeId")
                        ? 0
                        : Convert.ToInt32(reader["EmployeeId"]),

                    EmployeeName = reader["EmployeeName"]?.ToString() ?? "NA",
                    ECode = reader["ECode"]?.ToString() ?? string.Empty,
                    AttendanceDate = reader.GetNullableDateTime("AttendanceDate"),
                    PunchIn = reader.GetNullableTimeSpan("PunchIn"),
                    PunchOut = reader.GetNullableTimeSpan("PunchOut"),
                    RegularizePunchIn = reader.GetNullableTimeSpan("RegularizePunchIn"),
                    RegularizePunchOut = reader.GetNullableTimeSpan("RegularizePuncOut"),
                    IsRegularize = HRMSAPI.Utility.DataReaderExtensions.IsDBNull(reader, "IsRegularize")
                        ? false
                        : Convert.ToBoolean(reader["IsRegularize"]),
                    IsOnLeave = HRMSAPI.Utility.DataReaderExtensions.IsDBNull(reader, "IsOnLeave")
                        ? false
                        : Convert.ToBoolean(reader["IsOnLeave"]),
                    TotalWorkingMinutes = reader["TotalWorkingMinutes"]?.ToString() ?? "0 hours and 00 minutes",
                    Status = reader["Status"]?.ToString() ?? "Absent",
                    Punch1 = reader.GetNullableTimeSpan("Punch1"),
                    Punch2 = reader.GetNullableTimeSpan("Punch2"),
                    Punch3 = reader.GetNullableTimeSpan("Punch3"),
                    Punch4 = reader.GetNullableTimeSpan("Punch4"),
                    Punch5 = reader.GetNullableTimeSpan("Punch5"),
                    Punch6 = reader.GetNullableTimeSpan("Punch6"),
                    Punch7 = reader.GetNullableTimeSpan("Punch7"),
                    Punch8 = reader.GetNullableTimeSpan("Punch8"),
                    Punch9 = reader.GetNullableTimeSpan("Punch9"),
                    Punch10 = reader.GetNullableTimeSpan("Punch10"),
                    Punch11 = reader.GetNullableTimeSpan("Punch11"),
                    Punch12 = reader.GetNullableTimeSpan("Punch12"),
                    TotalWorkingDays = HRMSAPI.Utility.DataReaderExtensions.IsDBNull(reader, "TotalWorkingDays")
                        ? 0.0
                        : Convert.ToDouble(reader["TotalWorkingDays"]),
                    LateMinutes = HRMSAPI.Utility.DataReaderExtensions.IsDBNull(reader, "LateMinutes")
                        ? 0
                        : Convert.ToInt32(reader["LateMinutes"]),
                    EarlyMinutes = HRMSAPI.Utility.DataReaderExtensions.IsDBNull(reader, "EarlyMinutes")
                        ? 0
                        : Convert.ToInt32(reader["EarlyMinutes"]),
                    TotalMonthlyWorkingHours = reader["TotalMonthlyWorkingHours"]?.ToString() ?? "0 hours and 00 minutes",
                    ValidPunchCount = HRMSAPI.Utility.DataReaderExtensions.IsDBNull(reader, "ValidPunchCount")
                        ? 0
                        : Convert.ToInt32(reader["ValidPunchCount"])
                });
            }

            return attendances;
        }

      
        #region Attendance Request
        public async Task<int> CreateAttendanceRequestAsync(AttendanceRegularizationRequestDto requestDto, JwtLoginDetailDto loginDetail, string? fileUrl)

        {
            // Validate input parameters
            if (requestDto == null)
            {
                throw new ArgumentNullException(nameof(requestDto), "Attendance request data is required.");
            }

            if (loginDetail == null || string.IsNullOrEmpty(loginDetail.EmployeeId))
            {
                throw new UnauthorizedAccessException("User not authenticated.");
            }

            try
            {

                long employeeId;

                // Check if requestDto.EmployeeId has valid data (non-null and > 0)
                if (requestDto.EmployeeId.HasValue && requestDto.EmployeeId > 0)
                {
                    employeeId = requestDto.EmployeeId.Value;
                }
                else
                {
                    // Try to parse loginDetail.EmployeeId
                    if (!long.TryParse(loginDetail.EmployeeId, out employeeId))
                    {
                        throw new ArgumentException("Invalid EmployeeId in loginDetail.");
                    }
                }


                var isAlreadyRequested = await _context.tblAttendanceRegularizationRequests
                     .FirstOrDefaultAsync(r => r.EmployeeId == employeeId
                     && r.RequestDate.Date == requestDto.RequestDate.Date
                   && (r.StatusId == 1 || r.StatusId == 4));

                if (isAlreadyRequested != null)
                {
                    if (isAlreadyRequested.StatusId == 1)
                    {
                        throw new InvalidOperationException("An attendance request approval for this date already exists. Please wait for manager action.");
                    }
                    else if (isAlreadyRequested.StatusId == 4)
                    {
                        throw new InvalidOperationException("An attendance request pending for this date already exists. Please wait for manager action.");
                    }
                }



                // Fetch reporting head and manager ID in a single query if possible
                var reportingHead = await _context.tblEmployees
                    .Where(e => e.EmployeeId == employeeId)
                    .Select(e => new { e.ReportHeadEcode })
                    .FirstOrDefaultAsync();

                if (reportingHead == null)
                {
                    throw new InvalidOperationException("Employee not found.");
                }

                if (string.IsNullOrEmpty(reportingHead.ReportHeadEcode))
                {
                    throw new InvalidOperationException("Reporting head not assigned. Please update reporting head information.");
                }

                var reportingManagerId = await _context.tblEmployees
                    .Where(e => e.Ecode == reportingHead.ReportHeadEcode)
                    .Select(e => e.EmployeeId)
                    .FirstOrDefaultAsync();

                if (reportingManagerId == 0)
                {
                    throw new InvalidOperationException("Reporting head ID not found. Please update reporting head information.");
                }

                // Create the attendance request
                var request = new tblAttendanceRegularizationRequest
                {
                    EmployeeId = employeeId,
                    RequestDate = requestDto.RequestDate,
                    Reason = requestDto.Reason?.Trim(),
                    EmployeeRemarks = requestDto.Remarks?.Trim(),
                    StatusId = requestDto.StatusId ?? 4,
                    ReportingManagerId = reportingManagerId,
                    PunchIn = requestDto.PunchIn,
                    PunchOut = requestDto.PunchOut,
                    CreatedOn = DateTime.UtcNow,
                    CreatedBy = loginDetail.EmployeeId,
                    LastUpdatedBy = loginDetail.EmployeeId,
                    FileUrl = fileUrl,
                    PunchTypeId = requestDto.PunchTypeId
                };

                // Validate required fields
                if (request.EmployeeId == 0 || request.RequestDate == default)
                {
                    throw new ArgumentException("Employee ID and Request Date are required.");
                }

                // Use transaction for data consistency
                using var transaction = await _context.Database.BeginTransactionAsync();
                try
                {
                    _context.tblAttendanceRegularizationRequests.Add(request);
                    await _context.SaveChangesAsync();
                    await transaction.CommitAsync();

                    return (int)request.AttendanceRequestId;
                }
                catch (DbUpdateException ex)
                {
                    await transaction.RollbackAsync();
                    throw new InvalidOperationException("Failed to save attendance request due to database error.", ex);
                }
            }
            catch (Exception ex)
            {
                throw new InvalidOperationException("An error occurred while creating the attendance request.", ex);
            }
        }

        //public async Task<bool> UpdateAttendanceRequestStatusAsync(int requestId, UpdateAttendanceRequestDto updateDto, string updatedBy)
        //{
        //    // Validate input parameters
        //    if (requestId <= 0)
        //    {
        //        throw new ArgumentException("Request ID must be a positive integer.", nameof(requestId));
        //    }
        //    if (updateDto == null)
        //    {
        //        throw new ArgumentNullException(nameof(updateDto), "Update data is required.");
        //    }
        //    if (string.IsNullOrEmpty(updatedBy))
        //    {
        //        throw new ArgumentException("UpdatedBy cannot be null or empty.", nameof(updatedBy));
        //    }

        //    try
        //    {

        //        var request = await _context.tblAttendanceRegularizationRequests
        //            .FirstOrDefaultAsync(r => r.AttendanceRequestId == requestId);
        //        var Ecode = await _context.tblEmployees
        //            .Where(e => e.EmployeeId == request.EmployeeId)
        //            .Select(e => e.Ecode)
        //            .FirstOrDefaultAsync();
        //        if (request == null)
        //        {
        //            _logger.LogWarning("Attendance request not found for ID: {RequestId}", requestId);
        //            return false;
        //        }

        //        // Validate StatusId
        //        if (!IsValidStatusId(updateDto.StatusId))
        //        {
        //            throw new ArgumentException($"Invalid status ID: {updateDto.StatusId}", nameof(updateDto.StatusId));
        //        }

        //        // Update request properties
        //        request.StatusId = updateDto.StatusId;
        //        request.Remarks = updateDto.Remarks?.Trim();
        //        request.LastUpdatedBy = updatedBy;
        //        request.UpdatedOn = DateTime.UtcNow;

        //        if(updateDto.StatusId == 2)
        //        {
        //            var attendances = await _context.tblEmployeeMultiPunches
        //               .FirstOrDefaultAsync(a =>
        //                   a.UserID == Ecode &&
        //                   a.PunchDate.Date == request.RequestDate.Date);
        //            if (attendances != null)
        //            {
        //                // Update existing attendance record

        //                attendances.LastUpdatedBy = updatedBy;
        //                attendances.CreatedOn = DateTime.UtcNow;
        //                attendances.IsRegularize = false;

        //                _context.tblEmployeeMultiPunches.Update(attendances);
        //            }

        //        }
        //        if (updateDto.StatusId == 1)
        //        {
        //            var attendance = await _context.tblEmployeeMultiPunches
        //                .FirstOrDefaultAsync(a =>
        //                    a.UserID == Ecode &&
        //                    a.PunchDate.Date == request.RequestDate.Date);

        //            if (attendance == null)
        //            {
        //                _logger.LogWarning(
        //                    "No attendance record found for employee {EmployeeId} on date {RequestDate}",
        //                    Ecode,
        //                    request.RequestDate.Date);

        //                // Optionally create a new attendance record instead of silently skipping
        //                attendance = new tblEmployeeMultiPunch
        //                {
        //                    UserID = Ecode,
        //                    PunchDate = request.RequestDate.Date,
        //                    RegularizePunchIn = request.PunchIn,
        //                    RegularizePuncOut = request.PunchOut,
        //                    LastUpdatedBy = updatedBy,
        //                    CreatedOn = DateTime.UtcNow,
        //                    IsRegularize = true,
        //                    CreatedBy = updatedBy
        //                };
        //                _context.tblEmployeeMultiPunches.Add(attendance);
        //            }
        //            else
        //            {
        //                // Update existing attendance record
        //                attendance.RegularizePunchIn = request.PunchIn;
        //                attendance.RegularizePuncOut = request.PunchOut;
        //                attendance.LastUpdatedBy = updatedBy;
        //                attendance.CreatedOn = DateTime.UtcNow; 
        //                attendance.IsRegularize = true;

        //                _context.tblEmployeeMultiPunches.Update(attendance);
        //            }
        //        }

        //        // Use transaction for data consistency
        //        using var transaction = await _context.Database.BeginTransactionAsync();
        //        try
        //        {
        //            await _context.SaveChangesAsync();
        //            await transaction.CommitAsync();

        //            _logger.LogInformation(
        //                "Successfully updated attendance request {RequestId} with status {StatusId}",
        //                requestId,
        //                updateDto.StatusId);

        //            return true;
        //        }
        //        catch (DbUpdateException ex)
        //        {
        //            await transaction.RollbackAsync();
        //            _logger.LogError(ex,
        //                "Database error updating attendance request {RequestId}",
        //                requestId);
        //            throw new InvalidOperationException("Failed to update attendance request due to database error.", ex);
        //        }
        //    }
        //    catch (Exception ex)
        //    {
        //        _logger.LogError(ex,
        //            "Unexpected error updating attendance request status for request {RequestId}",
        //            requestId);
        //        throw new InvalidOperationException("An error occurred while updating the attendance request.", ex);
        //    }
        //}
        public async Task<bool> UpdateAttendanceRequestStatusAsync(int requestId, UpdateAttendanceRequestDto updateDto, string updatedBy)
        {
            // Input validation
            if (requestId <= 0) throw new ArgumentException("Request ID must be a positive integer.", nameof(requestId));
            if (updateDto == null) throw new ArgumentNullException(nameof(updateDto), "Update data is required.");
            if (string.IsNullOrEmpty(updatedBy)) throw new ArgumentException("UpdatedBy cannot be null or empty.", nameof(updatedBy));
            if (!IsValidStatusId(updateDto.StatusId)) throw new ArgumentException($"Invalid status ID: {updateDto.StatusId}", nameof(updateDto.StatusId));

            try
            {
                // Fetch request and employee code in single query
                var request = await _context.tblAttendanceRegularizationRequests
                    .Join(_context.tblEmployees,
                        r => r.EmployeeId,
                        e => e.EmployeeId,
                        (r, e) => new { Request = r, Ecode = e.Ecode })
                    .FirstOrDefaultAsync(x => x.Request.AttendanceRequestId == requestId);

                if (request == null)
                {
                    _logger.LogWarning("Attendance request not found for ID: {RequestId}", requestId);
                    return false;
                }

                // Update request properties
                request.Request.StatusId = updateDto.StatusId;
                request.Request.Remarks = updateDto.Remarks?.Trim();
                request.Request.LastUpdatedBy = updatedBy;
                request.Request.UpdatedOn = DateTime.UtcNow;

                // Handle attendance record
                var attendance = await _context.tblEmployeeMultiPunches
                    .FirstOrDefaultAsync(a => a.UserID == request.Ecode && a.PunchDate.Date == request.Request.RequestDate.Date);

                if (updateDto.StatusId == 1)
                {
                    if (attendance == null)
                    {
                        attendance = new tblEmployeeMultiPunch
                        {
                            UserID = request.Ecode,
                            PunchDate = request.Request.RequestDate.Date,
                            RegularizePunchIn = request.Request.PunchIn,
                            RegularizePuncOut = request.Request.PunchOut,
                            LastUpdatedBy = updatedBy,
                            CreatedOn = DateTime.UtcNow,
                            IsRegularize = true,
                            CreatedBy = updatedBy
                        };
                        _context.tblEmployeeMultiPunches.Add(attendance);
                    }
                    else
                    {
                        attendance.RegularizePunchIn = request.Request.PunchIn;
                        attendance.RegularizePuncOut = request.Request.PunchOut;
                        attendance.LastUpdatedBy = updatedBy;
                        attendance.CreatedOn = DateTime.UtcNow;
                        attendance.IsRegularize = true;
                        _context.tblEmployeeMultiPunches.Update(attendance);
                    }
                }
                else if (updateDto.StatusId == 2 && attendance != null) // Only update if entry exists
                {
                    attendance.LastUpdatedBy = updatedBy;
                    attendance.CreatedOn = DateTime.UtcNow;
                    attendance.IsRegularize = false;
                    _context.tblEmployeeMultiPunches.Update(attendance);
                }

                // Save changes with transaction
                using var transaction = await _context.Database.BeginTransactionAsync();
                try
                {
                    await _context.SaveChangesAsync();
                    await transaction.CommitAsync();
                    _logger.LogInformation("Successfully updated attendance request {RequestId} with status {StatusId}", requestId, updateDto.StatusId);
                    return true;
                }
                catch (DbUpdateException ex)
                {
                    await transaction.RollbackAsync();
                    _logger.LogError(ex, "Database error updating attendance request {RequestId}", requestId);
                    throw new InvalidOperationException("Failed to update attendance request due to database error.", ex);
                }
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Unexpected error updating attendance request status for request {RequestId}", requestId);
                throw new InvalidOperationException("An error occurred while updating the attendance request.", ex);
            }
        }
        public class PagedResult<T>
        {
            public List<T> Data { get; set; }
            public int TotalRecords { get; set; }

            public PagedResult(List<T> data, int totalRecords)
            {
                Data = data;
                TotalRecords = totalRecords;
            }
        }

      public async Task<PagedResult<AttendanceRegularizationRequestDto>> GetRegularizationRequestsAsync(
      long managerId,
      string role,
      int statusId = 0, // New parameter with default value 0
      int pageNumber = 1,
      int pageSize = 10,
      string? searchTerm = null)
        {
            // Validate input
            if (managerId <= 0)
            {
                throw new ArgumentException("Manager ID must be a positive integer.", nameof(managerId));
            }
            if (string.IsNullOrWhiteSpace(role))
            {
                throw new ArgumentException("Role cannot be empty or null.", nameof(role));
            }
            if (pageNumber < 1)
            {
                throw new ArgumentException("Page number must be greater than 0.", nameof(pageNumber));
            }
            if (pageSize < 1)
            {
                throw new ArgumentException("Page size must be greater than 0.", nameof(pageSize));
            }
            if (statusId < 0)
            {
                throw new ArgumentException("Status ID must be a non-negative integer.", nameof(statusId));
            }

            try
            {
                // Base query with Join
                var query = _context.tblAttendanceRegularizationRequests
                    .AsNoTracking()
                    .Join(
                        _context.tblEmployees,
                        request => request.EmployeeId,
                        employee => employee.EmployeeId,
                        (request, employee) => new { request, employee }
                    );

                // Apply filtering based on role
                if (role.Trim().ToLower() != "superadmin")
                {
                    query = query.Where(x => x.request.ReportingManagerId == managerId);
                }

                // Apply statusId filter
                if (statusId != 0)
                {
                    query = query.Where(x => x.request.StatusId == statusId);
                }

                // Apply search filter across all relevant columns
                if (!string.IsNullOrWhiteSpace(searchTerm))
                {
                    searchTerm = searchTerm.Trim().ToLower();
                    query = query.Where(x =>
                        (x.employee.FULL_NAME != null && x.employee.FULL_NAME.ToLower().Contains(searchTerm)) ||
                        (x.employee.FirstName != null && x.employee.FirstName.ToLower().Contains(searchTerm)) ||
                        (x.employee.LastName != null && x.employee.LastName.ToLower().Contains(searchTerm)) ||
                        (x.request.Reason != null && x.request.Reason.ToLower().Contains(searchTerm)) ||
                        (x.request.Remarks != null && x.request.Remarks.ToLower().Contains(searchTerm)) ||
                        (x.request.FileUrl != null && x.request.FileUrl.ToLower().Contains(searchTerm)) ||
                        x.request.AttendanceRequestId.ToString().Contains(searchTerm) ||
                        x.request.EmployeeId.ToString().Contains(searchTerm) ||
                        x.request.StatusId.ToString().Contains(searchTerm) ||
                        (x.request.PunchIn != null && x.request.PunchIn.ToString().ToLower().Contains(searchTerm)) ||
                        (x.request.PunchOut != null && x.request.PunchOut.ToString().ToLower().Contains(searchTerm)) ||
                        (x.employee.Ecode != null && x.employee.Ecode.ToLower().Contains(searchTerm))
                    );
                }

                // Get total record count before pagination
                int totalRecords = await query.CountAsync();

                // Apply pagination
                query = query
                    .Skip((pageNumber - 1) * pageSize)
                    .Take(pageSize);

                // Project to DTO
                //if () { }
                var result = await query
                    .Select(x => new AttendanceRegularizationRequestDto
                    {
                        AttendanceRequestId = x.request.AttendanceRequestId,
                        EmployeeId = x.request.EmployeeId,
                        RequestDate = x.request.RequestDate,
                        StatusId = x.request.StatusId,
                        EmployeeName = x.employee.FULL_NAME
                            ?? (x.employee.FirstName != null && x.employee.LastName != null
                                ? $"{x.employee.FirstName} {x.employee.LastName}"
                                : x.employee.FirstName
                                    ?? x.employee.LastName
                                    ?? "Unknown"),
                        PunchIn = (TimeSpan)x.request.PunchIn,
                        PunchOut = (TimeSpan)x.request.PunchOut,
                        Reason = x.request.Reason != null ? x.request.Reason.Trim() : null,
                        Remarks = x.request.Remarks !=null ? x.request.Remarks.Trim() : null,
                        EmployeeRemarks = x.request.EmployeeRemarks != null ? x.request.EmployeeRemarks.Trim() : null,
                        Attachment = x.request.FileUrl,
                        Ecode = x.employee.Ecode ?? "Unknown", // Simplified as per previous response
                        ReportHeadEcode = x.employee.ReportHeadEcode ?? "Unknown",
                        ReportHeadName =  _context.tblEmployees.AsNoTracking().AsQueryable().FirstOrDefault(row=>row.Ecode==x.employee.ReportHeadEcode).FULL_NAME ?? "Unknown",
                    })
                    .OrderByDescending(x => x.AttendanceRequestId)
                    .ToListAsync();

                return new PagedResult<AttendanceRegularizationRequestDto>(result, totalRecords);
            }
            catch (Exception ex)
            {
                // Log the exception (implement proper logging, e.g., with ILogger)
                throw new InvalidOperationException("Failed to retrieve regularization requests.", ex);
            }
        }
        public async Task<List<AttendanceRegularizationRequestDto>> GetRegularizationRequestsSelfAsync(long EmployeeId)
        {
            // Validate input
            if (EmployeeId <= 0)
            {
                throw new ArgumentException("EmployeeId must be a positive integer.", nameof(EmployeeId));
            }

            try
            {
                // Base query with Join
                var query = _context.tblAttendanceRegularizationRequests
                    .AsNoTracking()
                    .Where(r => r.EmployeeId == EmployeeId) // Filter by EmployeeId
                    .Join(
                        _context.tblEmployees,
                        request => request.EmployeeId,
                        employee => employee.EmployeeId,
                        (request, employee) => new { request, employee }
                    );

                // Project to DTO
                var result = await query
                    .Select(x => new AttendanceRegularizationRequestDto
                    {
                        AttendanceRequestId = x.request.AttendanceRequestId,
                        EmployeeId = x.request.EmployeeId,
                        RequestDate = x.request.RequestDate,
                        Reason = x.request.Reason.Trim(),
                        StatusId = x.request.StatusId,
                        EmployeeName = x.employee.FULL_NAME
                            ?? (x.employee.FirstName != null && x.employee.LastName != null
                                ? $"{x.employee.FirstName} {x.employee.LastName}"
                                : x.employee.FirstName
                                    ?? x.employee.LastName
                                    ?? "Unknown"),
                        PunchIn = (TimeSpan)x.request.PunchIn,
                        PunchOut = (TimeSpan)x.request.PunchOut,
                        Remarks = x.request.Remarks.Trim(),
                        EmployeeRemarks = x.request.EmployeeRemarks.Trim(),
                        Attachment = x.request.FileUrl,
                        Ecode = x.employee != null ? x.employee.Ecode ?? "Unknown" : "Unknown",
                    })
                    .OrderByDescending(x => x.AttendanceRequestId)
                    .ToListAsync();

                return result;
            }
            catch (Exception ex)
            {
                // Log the exception
                throw new InvalidOperationException("Failed to retrieve regularization requests.", ex);
            }
        }


        private bool IsValidStatusId(int statusId)
        {
           
            return statusId is >= 1 and <= 4; // Example range; adjust as needed
        }
        #endregion
        #region Attendance fetch and export
        public async Task FetchAndSavePunchesAsyncold12may(CancellationToken cancellationToken = default)
        {
            string connStr = _configuration.GetConnectionString("DefaultConnection");
            const int batchSize = 50000;
            int totalRecordsProcessed = 0;

            try
            {
                _logger.LogInformation("Starting FetchAndSavePunchesAsync.");

                // Step 1: Truncate TempEmployeePunches
                using (var conn = new SqlConnection(connStr))
                {
                    await conn.OpenAsync(cancellationToken);
                    using var truncateCmd = new SqlCommand("TRUNCATE TABLE TempEmployeePunches", conn)
                    {
                        CommandTimeout = 30
                    };
                    await truncateCmd.ExecuteNonQueryAsync(cancellationToken);
                    _logger.LogInformation("Truncated TempEmployeePunches.");
                }

                // Step 2: Read from SP and write in batches
                using (var conn = new SqlConnection(connStr))
                {
                    await conn.OpenAsync(cancellationToken);
                    using var cmd = new SqlCommand("prc_Daily_Attendance", conn)
                    {
                        CommandType = CommandType.StoredProcedure,
                        CommandTimeout = 600
                    };

                    using var reader = await cmd.ExecuteReaderAsync(cancellationToken);
                    var dataTable = CreateDataTableSchema();
                    int batchRecords = 0;

                    while (await reader.ReadAsync(cancellationToken))
                    {
                        string userId = reader["UserID"]?.ToString();
                        DateTime punchDate = reader.GetDateTime(reader.GetOrdinal("PDate"));

                        if (string.IsNullOrEmpty(userId) || punchDate == default)
                        {
                            _logger.LogWarning("Skipping invalid record: UserID={UserID}, PunchDate={PunchDate}", userId, punchDate);
                            continue;
                        }

                        dataTable.Rows.Add(
                            userId,
                            punchDate.Date,
                            ValidatePunch(reader["Punch1"]?.ToString()),
                            ValidatePunch(reader["Punch2"]?.ToString()),
                            ValidatePunch(reader["Punch3"]?.ToString()),
                            ValidatePunch(reader["Punch4"]?.ToString()),
                            ValidatePunch(reader["Punch5"]?.ToString()),
                            ValidatePunch(reader["Punch6"]?.ToString()),
                            ValidatePunch(reader["Punch7"]?.ToString()),
                            ValidatePunch(reader["Punch8"]?.ToString()),
                            ValidatePunch(reader["Punch9"]?.ToString()),
                            ValidatePunch(reader["Punch10"]?.ToString()),
                            ValidatePunch(reader["Punch11"]?.ToString()),
                            ValidatePunch(reader["Punch12"]?.ToString()),
                            reader.GetInt32(reader.GetOrdinal("NoOfPunches")),
                           /* reader.GetDouble(reader.GetOrdinal("TotalHours"))*/
                           Convert.ToDouble(reader["TotalHours"] ?? 0),
                            "System",
                            DateTimeOffset.UtcNow,
                            "System"
                        );

                        batchRecords++;
                        totalRecordsProcessed++;

                        if (batchRecords >= batchSize)
                        {
                            await WriteBatchToDatabaseAsync(connStr, dataTable, cancellationToken);
                            _logger.LogInformation("Inserted {BatchRecords} records into TempEmployeePunches.", batchRecords);
                            dataTable.Rows.Clear();
                            batchRecords = 0;
                        }
                    }

                    if (batchRecords > 0)
                    {
                        await WriteBatchToDatabaseAsync(connStr, dataTable, cancellationToken);
                        _logger.LogInformation("Inserted {BatchRecords} records into TempEmployeePunches.", batchRecords);
                    }

                    if (totalRecordsProcessed == 0)
                    {
                        _logger.LogWarning("No valid records processed.");
                        return;
                    }
                }

                // Step 3: Merge TempEmployeePunches into tblEmployeeMultiPunches
                using (var conn = new SqlConnection(connStr))
                {
                    await conn.OpenAsync(cancellationToken);
                    await MergeBatchesAsync(conn, batchSize, cancellationToken);
                }

                _logger.LogInformation("Completed FetchAndSavePunchesAsync with {TotalRecords} records processed.", totalRecordsProcessed);
            }
            catch (SqlException ex) when (ex.Number == -2)
            {
                _logger.LogError("SQL Timeout: {Message}\nStackTrace: {StackTrace}", ex.Message, ex.StackTrace);
                throw new TimeoutException("Database operation timed out.", ex);
            }
            catch (Exception ex)
            {
                _logger.LogError("Error in FetchAndSavePunchesAsync: {Message}\nStackTrace: {StackTrace}", ex.Message, ex.StackTrace);
                throw;
            }
        }
        public async Task FetchAndSavePunchesAsync(CancellationToken cancellationToken = default)
        {
            string connStr = _configuration.GetConnectionString("DefaultConnection");
            const int batchSize = 50000;
            int totalRecordsProcessed = 0;

            try
            {
                _logger.LogInformation("Starting FetchAndSavePunchesAsync for date: {Today}", DateTime.Today.ToString("yyyy-MM-dd"));

                // Step 1: Truncate TempEmployeePunches
                using (var conn = new SqlConnection(connStr))
                {
                    await conn.OpenAsync(cancellationToken);
                    using var truncateCmd = new SqlCommand("TRUNCATE TABLE TempEmployeePunches", conn)
                    {
                        CommandTimeout = 30
                    };
                    await truncateCmd.ExecuteNonQueryAsync(cancellationToken);
                    _logger.LogInformation("Truncated TempEmployeePunches.");
                }

                // Step 2: Read from SP and write in batches
                using (var conn = new SqlConnection(connStr))
                {
                    await conn.OpenAsync(cancellationToken);
                    using var cmd = new SqlCommand("prc_Daily_Attendance", conn)
                    {
                        CommandType = CommandType.StoredProcedure,
                        CommandTimeout = 0
                    };

                    using var reader = await cmd.ExecuteReaderAsync(cancellationToken);
                    var dataTable = CreateDataTableSchema();
                    int batchRecords = 0;

                    while (await reader.ReadAsync(cancellationToken))
                    {
                        string userId = reader["UserID"]?.ToString();
                        DateTime punchDate = reader.GetDateTime(reader.GetOrdinal("PDate"));

                        if (string.IsNullOrEmpty(userId) || punchDate == default)
                        {
                            _logger.LogWarning("Skipping invalid record: UserID={UserID}, PunchDate={PunchDate}", userId, punchDate);
                            continue;
                        }

                        // Validate that the punch date is today
                        //if (punchDate.Date != DateTime.Today)
                        //{
                        //    _logger.LogWarning("Skipping record with unexpected date: UserID={UserID}, PunchDate={PunchDate}", userId, punchDate);
                        //    continue;
                        //}

                        dataTable.Rows.Add(
                            userId,
                            punchDate.Date,
                            ValidatePunch(reader["Punch1"]?.ToString()),
                            ValidatePunch(reader["Punch2"]?.ToString()),
                            ValidatePunch(reader["Punch3"]?.ToString()),
                            ValidatePunch(reader["Punch4"]?.ToString()),
                            ValidatePunch(reader["Punch5"]?.ToString()),
                            ValidatePunch(reader["Punch6"]?.ToString()),
                            ValidatePunch(reader["Punch7"]?.ToString()),
                            ValidatePunch(reader["Punch8"]?.ToString()),
                            ValidatePunch(reader["Punch9"]?.ToString()),
                            ValidatePunch(reader["Punch10"]?.ToString()),
                            ValidatePunch(reader["Punch11"]?.ToString()),
                            ValidatePunch(reader["Punch12"]?.ToString()),
                            reader.GetInt32(reader.GetOrdinal("NoOfPunches")),
                            Convert.ToDouble(reader["TotalHours"] ?? "0"),
                            "System",
                            DateTimeOffset.UtcNow,
                            "System"
                        );

                        batchRecords++;
                        totalRecordsProcessed++;

                        if (batchRecords >= batchSize)
                        {
                            await WriteBatchToDatabaseAsync(connStr, dataTable, cancellationToken);
                            _logger.LogInformation("Inserted {BatchRecords} records into TempEmployeePunches.", batchRecords);
                            dataTable.Rows.Clear();
                            batchRecords = 0;
                        }
                    }

                    if (batchRecords > 0)
                    {
                        await WriteBatchToDatabaseAsync(connStr, dataTable, cancellationToken);
                        _logger.LogInformation("Inserted {BatchRecords} records into TempEmployeePunches.", batchRecords);
                    }

                    if (totalRecordsProcessed == 0)
                    {
                        _logger.LogWarning("No valid records processed for date: {Today}", DateTime.Today.ToString("yyyy-MM-dd"));
                        return;
                    }
                }

                // Step 3: Merge TempEmployeePunches into tblEmployeeMultiPunches
                using (var conn = new SqlConnection(connStr))
                {
                    await conn.OpenAsync(cancellationToken);
                    await MergeBatchesAsync(conn, batchSize, cancellationToken);
                }

                _logger.LogInformation("Completed FetchAndSavePunchesAsync with {TotalRecords} records processed for date: {Today}", totalRecordsProcessed, DateTime.Today.ToString("yyyy-MM-dd"));
            }
            catch (SqlException ex) when (ex.Number == -2)
            {
                _logger.LogError("SQL Timeout: {Message}\nStackTrace: {StackTrace}", ex.Message, ex.StackTrace);
                throw new TimeoutException("Database operation timed out.", ex);
            }
            catch (Exception ex)
            {
                _logger.LogError("Error in FetchAndSavePunchesAsync: {Message}\nStackTrace: {StackTrace}", ex.Message, ex.StackTrace);
                throw;
            }
        }
        private async Task WriteBatchToDatabaseAsync(string connStr, System.Data.DataTable dataTable, CancellationToken cancellationToken)
        {
            using var conn = new SqlConnection(connStr);
            await conn.OpenAsync(cancellationToken);

            using var bulkCopy = new SqlBulkCopy(conn, SqlBulkCopyOptions.KeepIdentity, null)
            {
                DestinationTableName = "TempEmployeePunches",
                BulkCopyTimeout = 120
            };
            ConfigureBulkCopyMappings(bulkCopy);
            await bulkCopy.WriteToServerAsync(dataTable, cancellationToken);
        }

        private async Task MergeBatchesAsync(SqlConnection conn, int batchSize, CancellationToken cancellationToken)
        {
            using var countCmd = new SqlCommand("SELECT COUNT(*) FROM TempEmployeePunches", conn)
            {
                CommandTimeout = 30
            };
            int totalRows = (int)await countCmd.ExecuteScalarAsync(cancellationToken);

            for (int offset = 0; offset < totalRows; offset += batchSize)
            {
                using var transaction = await conn.BeginTransactionAsync(cancellationToken);
                try
                {
                    using var mergeCmd = new SqlCommand(@"
                MERGE INTO tblEmployeeMultiPunches AS target
                USING (
                    SELECT * FROM TempEmployeePunches
                    ORDER BY UserID, PunchDate
                    OFFSET @Offset ROWS FETCH NEXT @BatchSize ROWS ONLY
                ) AS source
                ON target.UserID = source.UserID AND target.PunchDate = source.PunchDate
                WHEN MATCHED THEN
                    UPDATE SET
                        Punch1 = source.Punch1,
                        Punch2 = source.Punch2,
                        Punch3 = source.Punch3,
                        Punch4 = source.Punch4,
                        Punch5 = source.Punch5,
                        Punch6 = source.Punch6,
                        Punch7 = source.Punch7,
                        Punch8 = source.Punch8,
                        Punch9 = source.Punch9,
                        Punch10 = source.Punch10,
                        Punch11 = source.Punch11,
                        Punch12 = source.Punch12,
                        NoOfPunches = source.NoOfPunches,
                        TotalHours = source.TotalHours,
                        LastUpdatedBy = source.LastUpdatedBy,
                        CreatedOn = source.CreatedOn
                WHEN NOT MATCHED THEN
                    INSERT (
                        UserID, PunchDate, Punch1, Punch2, Punch3, Punch4, Punch5, Punch6, 
                        Punch7, Punch8, Punch9, Punch10, Punch11, Punch12, 
                        NoOfPunches, TotalHours, CreatedBy, CreatedOn, LastUpdatedBy
                    )
                    VALUES (
                        source.UserID, source.PunchDate, source.Punch1, source.Punch2, source.Punch3, 
                        source.Punch4, source.Punch5, source.Punch6, source.Punch7, source.Punch8, 
                        source.Punch9, source.Punch10, source.Punch11, source.Punch12, 
                        source.NoOfPunches, source.TotalHours, source.CreatedBy, source.CreatedOn, source.LastUpdatedBy
                    );", conn, (SqlTransaction)transaction)
                    {
                        CommandTimeout = 120
                    };

                    mergeCmd.Parameters.AddWithValue("@Offset", offset);
                    mergeCmd.Parameters.AddWithValue("@BatchSize", batchSize);

                    await mergeCmd.ExecuteNonQueryAsync(cancellationToken);
                    await transaction.CommitAsync(cancellationToken);
                }
                catch
                {
                    await transaction.RollbackAsync(cancellationToken);
                    throw;
                }
            }
        }

        private static System.Data.DataTable CreateDataTableSchema()
        {
            var dt = new System.Data.DataTable();
           // dt.Columns.Add("Machine_Type", typeof(string));
            dt.Columns.Add("UserID", typeof(string));
            dt.Columns.Add("PunchDate", typeof(DateTime));
            dt.Columns.Add("Punch1", typeof(string));
            dt.Columns.Add("Punch2", typeof(string));
            dt.Columns.Add("Punch3", typeof(string));
            dt.Columns.Add("Punch4", typeof(string));
            dt.Columns.Add("Punch5", typeof(string));
            dt.Columns.Add("Punch6", typeof(string));
            dt.Columns.Add("Punch7", typeof(string));
            dt.Columns.Add("Punch8", typeof(string));
            dt.Columns.Add("Punch9", typeof(string));
            dt.Columns.Add("Punch10", typeof(string));
            dt.Columns.Add("Punch11", typeof(string));
            dt.Columns.Add("Punch12", typeof(string));
            dt.Columns.Add("NoOfPunches", typeof(int));
            dt.Columns.Add("TotalHours", typeof(double));
            dt.Columns.Add("CreatedBy", typeof(string));
            dt.Columns.Add("CreatedOn", typeof(DateTimeOffset));
            dt.Columns.Add("LastUpdatedBy", typeof(string));
            return dt;
        }

        private static void ConfigureBulkCopyMappings(SqlBulkCopy bulkCopy)
        {
         //   bulkCopy.ColumnMappings.Add("Machine_Type", "Machine_Type");
            bulkCopy.ColumnMappings.Add("UserID", "UserID");
            bulkCopy.ColumnMappings.Add("PunchDate", "PunchDate");
            bulkCopy.ColumnMappings.Add("Punch1", "Punch1");
            bulkCopy.ColumnMappings.Add("Punch2", "Punch2");
            bulkCopy.ColumnMappings.Add("Punch3", "Punch3");
            bulkCopy.ColumnMappings.Add("Punch4", "Punch4");
            bulkCopy.ColumnMappings.Add("Punch5", "Punch5");
            bulkCopy.ColumnMappings.Add("Punch6", "Punch6");
            bulkCopy.ColumnMappings.Add("Punch7", "Punch7");
            bulkCopy.ColumnMappings.Add("Punch8", "Punch8");
            bulkCopy.ColumnMappings.Add("Punch9", "Punch9");
            bulkCopy.ColumnMappings.Add("Punch10", "Punch10");
            bulkCopy.ColumnMappings.Add("Punch11", "Punch11");
            bulkCopy.ColumnMappings.Add("Punch12", "Punch12");
            bulkCopy.ColumnMappings.Add("NoOfPunches", "NoOfPunches");
            bulkCopy.ColumnMappings.Add("TotalHours", "TotalHours");
            bulkCopy.ColumnMappings.Add("CreatedBy", "CreatedBy");
            bulkCopy.ColumnMappings.Add("CreatedOn", "CreatedOn");
            bulkCopy.ColumnMappings.Add("LastUpdatedBy", "LastUpdatedBy");
        }

        private static string ValidatePunch(string punch)
        {
            if (string.IsNullOrEmpty(punch) || punch == "00:00:00") return punch;
            return punch.Length <= 8 && TimeSpan.TryParse(punch, out _) ? punch : "";
        }
        public async Task<List<PunchFetchDto>> FetchPunchesRange(DateTime fromDate, DateTime toDate, string? ecode)
        {
            List<PunchFetchDto> punches = new();

            using (var connection = _context.Database.GetDbConnection())
            {
                await connection.OpenAsync();

                using (var command = connection.CreateCommand())
                {
                    command.CommandText = "SELECT * FROM fn_GetMonthlyPunchesRange_productionnewnick(@FromDate, @ToDate, @ECode)";
                    command.CommandType = CommandType.Text;

                    var fromDateParam = command.CreateParameter();
                    fromDateParam.ParameterName = "@FromDate";
                    fromDateParam.Value = fromDate;
                    command.Parameters.Add(fromDateParam);

                    var toDateParam = command.CreateParameter();
                    toDateParam.ParameterName = "@ToDate";
                    toDateParam.Value = toDate;
                    command.Parameters.Add(toDateParam);

                    var ecodeParam = command.CreateParameter();
                    ecodeParam.ParameterName = "@ECode";
                    ecodeParam.Value = string.IsNullOrWhiteSpace(ecode) ? DBNull.Value : (object)ecode;
                    command.Parameters.Add(ecodeParam);

                    using (var reader = await command.ExecuteReaderAsync())
                    {
                        while (await reader.ReadAsync())
                        {
                            TimeSpan? GetNullableTimeSpan(string columnName)
                            {
                                if (reader.IsDBNull(reader.GetOrdinal(columnName)))
                                    return null;
                                string value = reader[columnName].ToString();
                                if (string.IsNullOrEmpty(value) || value == "00:00:00")
                                    return null;
                                try
                                {
                                    return TimeSpan.Parse(value);
                                }
                                catch (FormatException)
                                {
                                    return null;
                                }
                            }

                            string GetPunchTime(string columnName)
                            {
                                if (reader.IsDBNull(reader.GetOrdinal(columnName)))
                                    return "00:00:00";
                                string value = reader[columnName].ToString();
                                return string.IsNullOrEmpty(value) || value == "00:00:00" ? "00:00:00" : value;
                            }

                            punches.Add(new PunchFetchDto
                            {
                               
                                EmployeeId = reader.IsDBNull(reader.GetOrdinal("EmployeeId"))
                                    ? 0
                                    : Convert.ToInt32(reader["EmployeeId"]),
                                EmployeeName = reader["EmployeeName"]?.ToString() ?? "NA",
                                ECode = reader["ECode"]?.ToString() ?? string.Empty,
                                AttendanceDate = reader.IsDBNull(reader.GetOrdinal("AttendanceDate"))
                                    ? null
                                    : Convert.ToDateTime(reader["AttendanceDate"]),
                                MachineType = reader["Machine_Type"]?.ToString() ?? "N/A",
                                DesignationName = reader["DesignationName"]?.ToString() ?? "N/A",
                                LocationName = reader["LocationName"]?.ToString() ?? "N/A",
                                STCode = reader["STCode"]?.ToString() ?? "N/A",
                                DepartmentName = reader["DepartmentName"]?.ToString() ?? "N/A",
                                Punch1 = GetPunchTime("Punch1"),
                                Punch2 = GetPunchTime("Punch2"),
                                Punch3 = GetPunchTime("Punch3"),
                                Punch4 = GetPunchTime("Punch4"),
                                Punch5 = GetPunchTime("Punch5"),
                                Punch6 = GetPunchTime("Punch6"),
                                Punch7 = GetPunchTime("Punch7"),
                                Punch8 = GetPunchTime("Punch8"),
                                Punch9 = GetPunchTime("Punch9"),
                                Punch10 = GetPunchTime("Punch10"),
                                Punch11 = GetPunchTime("Punch11"),
                                Punch12 = GetPunchTime("Punch12"),
                                PunchIn = GetNullableTimeSpan("PunchIn"),
                                PunchOut = GetNullableTimeSpan("PunchOut"),
                                RegularizePunchIn = GetPunchTime("RegularizePunchIn"),
                                RegularizePuncOut = GetPunchTime("RegularizePuncOut"),
                                IsRegularize = reader.IsDBNull(reader.GetOrdinal("IsRegularize"))
                                    ? false
                                    : Convert.ToBoolean(reader["IsRegularize"]),
                         
                                TotalWorkingMinutes = reader["TotalWorkingMinutes"]?.ToString() ?? "0 hours and 00 minutes",
                                Status = reader["Status"]?.ToString() ?? "Absent",
                                LateMinutes = reader.IsDBNull(reader.GetOrdinal("LateMinutes"))
                                    ? 0
                                    : Convert.ToInt32(reader["LateMinutes"]),
                                EarlyMinutes = reader.IsDBNull(reader.GetOrdinal("EarlyMinutes"))
                                    ? 0
                                    : Convert.ToInt32(reader["EarlyMinutes"]),
                                TotalMonthlyWorkingHours = reader["TotalMonthlyWorkingHours"]?.ToString() ?? "0 hours and 00 minutes",
                                TotalWorkingDays = (int?)(reader.IsDBNull(reader.GetOrdinal("TotalWorkingDays"))
                                    ? 0.0
                                    : Convert.ToDouble(reader["TotalWorkingDays"]))
                            });
                        }
                    }
                }
            }

            return punches;
        }
        #endregion

    }
}
