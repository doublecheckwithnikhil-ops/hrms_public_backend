namespace HRMSAPI.DTO
{
    public class GetEmployeeDetailsResult
    {
        public int TotalEmployees { get; set; }
        public int EmployeeId { get; set; }
        public string FullName { get; set; }
        public string DepartmentName { get; set; }
        public string DesignationName { get; set; }
        public string LocationName { get; set; }
        public string StoreCode { get; set; }
        public string Ecode { get; set; }
        public object ReportHeadEcode { get; internal set; }
        public string STCode { get; internal set; }
        public bool IsActive { get; internal set; }
        public bool IsDeleted { get; internal set; }

        public string dateOfJoining { get; internal set; }
        public string ReportHeadName { get; internal set; }
    }
    public class GetEmployeeDetailsResultNew
    {
        public int? TotalEmployees { get; set; } // Nullable to handle output parameter
        public long EmployeeId { get; set; } // Changed to long for BIGINT
        public long CandidateId { get; set; } // Changed to long for BIGINT
        public string FullName { get; set; }
        public string DepartmentName { get; set; }
        public string DesignationName { get; set; }
        public string LocationName { get; set; }
        public string StoreCode { get; set; } // Maps to STCode in stored procedure
        public string Ecode { get; set; }
        public object ReportHeadEcode { get; internal set; } // Kept as object per request
        public string STCode { get; internal set; } // Kept per request, can map to same STCode
        public bool IsActive { get; internal set; }
        public bool IsDeleted { get; internal set; }
        public string LocBasedECode { get; set; }
        public DateTime? DateOfJoining { get; set; }
        public bool? IsStore { get; set; }
        public DateTime? CreatedOn { get; set; }
        public DateTime? UpdatedOn { get; set; }
        public string? CreatedBy { get; set; }
        public string? UpdatedBy { get; set; }
    }

    public class GetEmployeeDetailsResultNew_Hold
    {
        public int TotalEmployees { get; set; }
        public int EmployeeId { get; set; }
        public int CandidateId { get; set; }
        public string FullName { get; set; }
        public string DepartmentName { get; set; }
        public string DesignationName { get; set; }
        public string LocationName { get; set; }
        public string StoreCode { get; set; }
        public string Ecode { get; set; }
        public object ReportHeadEcode { get; internal set; }
        public string STCode { get; internal set; }
        public bool IsActive { get; internal set; }
        public bool IsDeleted { get; internal set; }
        public bool IsResigned { get; internal set; }

        public string LocBasedECode { get; set; }
        public DateTime? DateOfJoining { get; set; }
        public DateTime? DateOfLeft { get; set; }
        public DateTime? DateOfResignation { get; set; }
        public decimal Payble_Days { get; set; }
        public decimal Final_Amount { get; set; }


    }
}
