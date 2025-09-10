namespace HRMSAPI.Data
{
    public class tblInterviewRounds
    {
        public int Id { get; set; }
        public int ScheduleId { get; set; }
        public int RoundId { get; set; }
        public int InterviewerId { get; set; }
        public string? FeedBack { get; set; }
        public string? Status { get; set; }
        public string? InterviewerStatus { get; set; }
    }
}
