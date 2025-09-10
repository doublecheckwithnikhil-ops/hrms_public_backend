using HRMSAPI.Data;
using HRMSAPI.DTO;
using HRMSAPI.Interfaces;
using Microsoft.EntityFrameworkCore;
using static Emgu.CV.Stitching.Stitcher;

public class EmployeeSeparationService : IEmployeeSeparationService
{
    private readonly HRMSContext _context; // Replace with your actual DbContext

    public EmployeeSeparationService(HRMSContext context)
    {
        _context = context;
    }

    public async Task<bool> CreateEmployeeSeparationAsync(EmployeeSeparationDto model)
    {
        try
        {
            // Validate EmployeeId exists
            var employeeExists = await _context.tblEmployees.AnyAsync(e => e.EmployeeId == model.EmployeeId);
            if (!employeeExists)
            {
                throw new Exception("Employee does not exist.");
            }

            // Validate ResignationType exists and get ResignationTypeId
            var resignationType = await _context.tblResignationTypes
                .FirstOrDefaultAsync(r => r.ResignationTypeId == model.ResignationTypeId);
            if (resignationType == null)
            {
                throw new Exception("Invalid Resignation Type.");
            }

            // Map model to entity
            var separation = new tblEmployeeSepration
            {
                EmployeeId = model.EmployeeId,
                LastDay = model.LastDay,
                NoticePeriod = model.NoticePeriod,
                ResignationTypeId = resignationType.ResignationTypeId,
                ResignationDate = model.ResignationDate,
                Remarks = model.Remarks,
                IsApprovedByManager = model.IsApprovedByManager,
                IsApprovedByHR = false,
            };

            // Add to database
            _context.tblEmployeeSeprations.Add(separation);
            await _context.SaveChangesAsync();

            return true;
        }
        catch (Exception)
        {
            throw; // Rethrow to be handled by controller
        }
    }
    public async Task<List<EmployeeSeparationResponseDto>> GetEmployeeSeparationsAsync(long empId)
    {
        try
        {
            var separations = await _context.tblEmployeeSeprations
                .Where(s => s.EmployeeId == empId)
                .Join(
                    _context.tblResignationTypes,
                    separation => separation.ResignationTypeId,
                    resignationType => resignationType.ResignationTypeId,
                    (separation, resignationType) => new EmployeeSeparationResponseDto
                    {
                        EmployeeSeprationId = separation.EmployeeSeprationId,
                        EmpId = separation.EmployeeId,
                        LastDay = separation.LastDay,
                        NoticePeriod = separation.NoticePeriod,
                        ResignationType = resignationType.ResignationTypeName,
                        ResignationDate = separation.ResignationDate,
                        Remarks = separation.Remarks,
                        IsApprovedByManager = separation.IsApprovedByManager,
                        IsApprovedByHR = separation.IsApprovedByHR,
                        IsRevoked = separation.IsRevoked ?? false, // Safely handle null
                        ReportingHeadStatus = separation.IsApprovedByManager == true ? "Approved" :
                                             separation.IsApprovedByManager == false ? "Rejected" : "Pending",
                        HRStatus = separation.IsApprovedByHR == true ? "Approved" :
                                   separation.IsApprovedByHR == false ? "Rejected" : "Pending",
                        Status = separation.IsRevoked == true ? "Revoked" :
                                 (separation.IsApprovedByManager == true && separation.IsApprovedByHR == true) ? "Approved" :
                                 (separation.IsApprovedByManager == false || separation.IsApprovedByHR == false) ? "Rejected" : "Pending"
                    })
                .ToListAsync();

            return separations;
        }
        catch (Exception)
        {
            throw; // Rethrow to be handled by controller
        }
    }
    public async Task<List<EmployeeSeparationResponseDto>> GetEmployeeSeparationsByManagerIdAsync(long empId)
    {
        try
        {
            var separations = await _context.tblEmployeeSeprations
                .Where(s => s.EmployeeId == empId)
                .Join(
                    _context.tblResignationTypes,
                    separation => separation.ResignationTypeId,
                    resignationType => resignationType.ResignationTypeId,
                    (separation, resignationType) => new EmployeeSeparationResponseDto
                    {
                        EmployeeSeprationId = separation.EmployeeSeprationId,
                        EmpId = separation.EmployeeId,
                        LastDay = separation.LastDay,
                        NoticePeriod = separation.NoticePeriod,
                        ResignationType = resignationType.ResignationTypeName,
                        ResignationDate = separation.ResignationDate,
                        Remarks = separation.Remarks,
                        IsApprovedByManager = separation.IsApprovedByManager
                    })
                .ToListAsync();

            return separations;
        }
        catch (Exception)
        {
            throw; // Rethrow to be handled by controller
        }
    }
    public async Task<(List<EmployeeSeparationResponseDto> PaginatedResignations, int TotalCount)> GetResignationsByManagerAsync(long? managerId, int pageNumber, int pageSize, string searchTerm)
    {
        try
        {
            IQueryable<EmployeeSeparationResponseDto> query = _context.tblEmployeeSeprations
                .Join(
                    _context.tblResignationTypes,
                    separation => separation.ResignationTypeId,
                    resignationType => resignationType.ResignationTypeId,
                    (separation, resignationType) => new { separation, resignationType })
                .Join(
                    _context.tblEmployees,
                    combined => combined.separation.EmployeeId,
                    employee => employee.EmployeeId,
                    (combined, employee) => new EmployeeSeparationResponseDto
                    {
                        EmployeeSeprationId = combined.separation.EmployeeSeprationId,
                        EmpId = Convert.ToInt32(combined.separation.EmployeeId),
                        LastDay = combined.separation.LastDay,
                        NoticePeriod = combined.separation.NoticePeriod,
                        ResignationType = combined.resignationType.ResignationTypeName,
                        ResignationDate = combined.separation.ResignationDate,
                        Remarks = combined.separation.Remarks,
                        IsApprovedByManager = combined.separation.IsApprovedByManager,
                        ReportHeadEcode = employee.ReportHeadEcode,
                        Status = combined.separation.IsRevoked == true ? "Revoked" :
                                 combined.separation.IsApprovedByManager ? "Approved" : "Pending",
                        FullName = employee.FULL_NAME,
                        Firstname = employee.FirstName,
                        LastName = employee.LastName,
                        Email = employee.EMAIL_ADDRESS,
                    });

            if (managerId.HasValue)
            {
                var managerEmployee = await _context.tblEmployees
                    .FirstOrDefaultAsync(e => e.EmployeeId == managerId.Value);

                if (managerEmployee == null)
                {
                    return (new List<EmployeeSeparationResponseDto>(), 0);
                }

                var reportingEmployees = await _context.tblEmployees
                    .Where(e => e.ReportHeadEcode == managerEmployee.Ecode)
                    .Select(e => e.EmployeeId)
                    .ToListAsync();

                query = query.Where(s => reportingEmployees.Contains(Convert.ToInt32(s.EmpId)));
            }

            // Apply search filter across all columns if searchTerm is provided
            if (!string.IsNullOrWhiteSpace(searchTerm))
            {
                searchTerm = searchTerm.ToLower();
                query = query.Where(s =>
                    s.EmployeeSeprationId.ToString().Contains(searchTerm) ||
                    s.EmpId.ToString().Contains(searchTerm) || s.Firstname.ToString().Contains(searchTerm) ||
                    s.LastName.ToString().Contains(searchTerm) || s.FullName.ToString().Contains(searchTerm) 
                    || s.Email.ToString().Contains(searchTerm) || s.NoticePeriod.ToString().Contains(searchTerm) ||
                      (s.ResignationType != null && s.ResignationType.ToLower().Contains(searchTerm)) ||
                   
                    (s.Remarks != null && s.Remarks.ToLower().Contains(searchTerm)) ||
                    s.IsApprovedByManager.ToString().ToLower().Contains(searchTerm) ||
                    (s.ReportHeadEcode != null && s.ReportHeadEcode.ToString().Contains(searchTerm)));
            }

            // Get total count before pagination
            int totalCount = await query.CountAsync();

            // Apply pagination
            query = query
                .Skip((pageNumber - 1) * pageSize)
                .Take(pageSize);

            var resignations = await query.ToListAsync();
            return (resignations, totalCount);
        }
        catch (Exception)
        {
            throw;
        }
    }
    public async Task<bool> ProcessSeparationActionAsync(int employeeSeprationId, long userId, string actionType, string remarks, string role)
    {
        try
        {
            role = role?.ToLower();
            actionType = actionType?.ToLower();

            var separation = await _context.tblEmployeeSeprations
                .Include(s => s.Employee)
                .FirstOrDefaultAsync(s => s.EmployeeSeprationId == employeeSeprationId);

            if (separation == null)
            {
                throw new Exception("Separation request not found.");
            }

            // Check if resignation is revoked or processed by HR
            if (separation.IsRevoked == true || (separation.IsRevoked != null && separation.IsRevoked != false))
            {
                throw new Exception("Cannot process: Resignation has already been revoked.");
            }

            if (separation.IsApprovedByHR != null)
            {
                throw new Exception("Cannot process: Resignation has already been processed by HR.");
            }

            if (actionType == "revoke")
            {
                // Validate that the user is the employee who submitted the resignation
                if (separation.EmployeeId != userId)
                {
                    throw new Exception("Unauthorized: Only the employee who submitted the resignation can revoke it.");
                }

                // Check if the resignation is already approved by manager
                if (separation.IsApprovedByManager == true)
                {
                    throw new Exception("Cannot revoke: Resignation has already been approved by manager.");
                }

                // Mark as revoked and store remarks
                separation.IsRevoked = true;
                separation.ManagerRemarks = remarks ?? "Revoked by employee";
                _context.tblEmployeeSeprations.Update(separation);
            }
            else if (actionType == "approve" || actionType == "rejected")
            {
                if (role == "hr")
                {
                    // HR action: Validate role and manager approval
                    if (role != "hr")
                    {
                        throw new Exception("Unauthorized: Only HR personnel can approve/reject this request.");
                    }

                    if (separation.IsApprovedByManager != true)
                    {
                        throw new Exception("Cannot process: Manager approval is required before HR action.");
                    }

                    // Update HR approval status and remarks
                    separation.IsApprovedByHR = actionType == "approve";
                    separation.HRRemarks = remarks;
                    _context.tblEmployeeSeprations.Update(separation);
                }
                else
                {
                    // Manager action: Validate reporting hierarchy, no role check
                    var managerEmployee = await _context.tblEmployees
                        .FirstOrDefaultAsync(e => e.EmployeeId == userId);

                    if (managerEmployee == null)
                    {
                        throw new Exception("Manager not found.");
                    }

                    if (separation.Employee?.ReportHeadEcode != managerEmployee.Ecode)
                    {
                        throw new Exception("Unauthorized: Manager does not have permission to approve/reject this request.");
                    }

                    // Update manager approval status and remarks
                    separation.IsApprovedByManager = actionType == "approve";
                    separation.ManagerRemarks = remarks;
                    _context.tblEmployeeSeprations.Update(separation);
                }
            }
            else
            {
                throw new Exception("Invalid action type. Use 'Approve', 'Rejected', or 'Revoke'.");
            }

            await _context.SaveChangesAsync();
            return true;
        }
        catch (Exception)
        {
            throw;
        }
    }
    public async Task<EmployeeSeparationResponseSDto> GetEmployeeSeparationByIdAsync(int separationId)
    {
        try
        {
            var separation = await _context.tblEmployeeSeprations
                .Where(s => s.EmployeeSeprationId == separationId)
                .GroupJoin(_context.tblEmployees,
                    s => s.EmployeeId,
                    e => e.EmployeeId,
                    (s, e) => new { s, e })
                .SelectMany(
                    x => x.e.DefaultIfEmpty(),
                    (x, e) => new
                    {
                        x.s.EmployeeSeprationId,
                        x.s.EmployeeId,
                        FirstName = e != null ? e.FirstName : null,
                        LastName = e != null ? e.LastName : null,
                        FullName = e != null ? e.FirstName + " " + e.LastName : null,
                        JoinDate = e != null ? e.JOINING_DATE : null,
                        DepartmentId = e != null ? e.DepartmentId : null,
                        ReportingHeadEcode = e != null ? e.ReportHeadEcode : null, // Fixed typo here
                        x.s.LastDay,
                        x.s.NoticePeriod,
                        x.s.ResignationTypeId,
                        x.s.ResignationDate,
                        x.s.Remarks,
                        x.s.IsApprovedByManager,
                        x.s.ManagerRemarks,
                        x.s.IsRevoked
                    })
                .GroupJoin(_context.tblDepartments,
                    s => s.DepartmentId,
                    d => d.DepartmentId,
                    (s, d) => new { s, d })
                .SelectMany(
                    x => x.d.DefaultIfEmpty(),
                    (x, d) => new
                    {
                        x.s.EmployeeSeprationId,
                        x.s.EmployeeId,
                        x.s.FirstName,
                        x.s.LastName,
                        x.s.FullName,
                        x.s.JoinDate,
                        x.s.DepartmentId,
                        DepartmentName = d != null ? d.DepartmentName : null,
                        x.s.ReportingHeadEcode,
                        x.s.LastDay,
                        x.s.NoticePeriod,
                        x.s.ResignationTypeId,
                        x.s.ResignationDate,
                        x.s.Remarks,
                        x.s.IsApprovedByManager,
                        x.s.ManagerRemarks,
                        x.s.IsRevoked
                    })
                .GroupJoin(_context.tblEmployees,
                    s => s.ReportingHeadEcode,
                    re => re.Ecode,
                    (s, re) => new { s, re })
                .SelectMany(
                    x => x.re.DefaultIfEmpty(),
                    (x, re) => new EmployeeSeparationResponseSDto
                    {
                        Id = x.s.EmployeeSeprationId,
                        EmployeeId = x.s.EmployeeId,
                        FirstName = x.s.FirstName,
                        LastName = x.s.LastName,
                        FullName = x.s.FullName,
                        JoinDate = x.s.JoinDate,
                        DepartmentId = x.s.DepartmentId,
                        DepartmentName = x.s.DepartmentName,
                        ReportingHeadEcode = x.s.ReportingHeadEcode,
                        ReportingHeadName = re != null ? re.FirstName + " " + re.LastName : null,
                        LastDay = x.s.LastDay,
                        NoticePeriod = x.s.NoticePeriod,
                        ResignationTypeId = x.s.ResignationTypeId,
                        ResignationDate = x.s.ResignationDate,
                        Remarks = x.s.Remarks,
                        IsApprovedByManager = x.s.IsApprovedByManager,
                        ManagerRemarks = x.s.ManagerRemarks,
                        IsRevoked = x.s.IsRevoked
                    })
                .FirstOrDefaultAsync();

            return separation; // Return null if not found
        }
        catch (Exception)
        {
            throw; // Rethrow to be handled by controller
        }
    }
}

