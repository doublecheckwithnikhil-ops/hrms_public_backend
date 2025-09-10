namespace HRMSAPI.DTO
{
    public class ShiftMasterDto
    {
        public int ShiftID { get; set; }

        public string? ShiftName { get; set; }

        public TimeSpan StartTime { get; set; }

        public TimeSpan EndTime { get; set; }

    }
}
