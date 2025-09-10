namespace HRMSAPI.DTO
{
    public class EmployeeRoleDto
    {
        public long EmployeeRoleId { get; set; }
        public long EmployeeId { get; set; }
        public int RoleId { get; set; }
        public string AssignedBy { get; set; }
        public string LastUpdatedBy { get; set; }
    }
}
