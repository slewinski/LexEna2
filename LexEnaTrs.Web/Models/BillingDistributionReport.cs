using System.Xml.Serialization;

namespace LexEnaTrs.Web.Models
{
    // Server-owned, immutable report payload; never accepted from the browser.
    [XmlRoot("BillingDistributionReportData")]
    public sealed class BillingDistributionReportData
    {
        public string BatchName { get; set; }
        public string SourceFileName { get; set; }
        public string BranchName { get; set; }
        public string StateLabel { get; set; }
        public string GeneratedAtText { get; set; }
        public string GeneratedBy { get; set; }
        public string ProposalDateText { get; set; }
        public string ApprovalDateText { get; set; }
        public string ApprovedBy { get; set; }
        public string SignatureNote { get; set; }
        public int AssignedCount { get; set; }
        public decimal AssignedAmount { get; set; }
        public int ExcludedCount { get; set; }
        public decimal ExcludedAmount { get; set; }
        public int OtherCount { get; set; }
        public decimal OtherAmount { get; set; }
        public int TotalCount { get; set; }
        public decimal TotalAmount { get; set; }
        [XmlArrayItem("BillingDistributionReportRow")]
        public BillingDistributionReportRow[] Rows { get; set; }
    }

    public sealed class BillingDistributionReportRow
    {
        public int CategorySort { get; set; }
        public string OfficeKey { get; set; }
        public string GroupName { get; set; }
        public int RowNumber { get; set; }
        public int WienaCaseId { get; set; }
        public string Signature { get; set; }
        public string SignatureBeforeApproval { get; set; }
        public string DebtorName { get; set; }
        public string CustomerNumber { get; set; }
        public decimal Amount { get; set; }
        public int CaseCount { get; set; }
        public string Note { get; set; }
    }
}
