using System;

namespace HRMSAPI.DTO
{
    public class HolidayMasterUpsertDto
    {
        public int? Id { get; set; }
        public int? LocationType { get; set; }
        public string LocationValue { get; set; }
        public string HolidayName { get; set; }
        public DateTime? HolidayDate { get; set; }
    }

    public class HolidayMasterResponseDto
    {
        public int Id { get; set; }
        public int? LocationType { get; set; }
        public string LocationTypeName { get; set; }
        public string LocationValue { get; set; }
        public string HolidayName { get; set; }
        public DateTime? HolidayDate { get; set; }
        public bool? IsActive { get; set; }
        public bool? IsDeleted { get; set; }
        public DateTime? CreatedOn { get; set; }
        public string CreatedBy { get; set; }
        public string UpdatedBy { get; set; }
        public DateTime? UpdatedOn { get; set; }
    }

    public class HolidayMasterUploadDto
    {
        public string LocationTypeName { get; set; }
        public string LocationValue { get; set; }
        public string HolidayName { get; set; }
        public DateTime? HolidayDate { get; set; }
    }
}
