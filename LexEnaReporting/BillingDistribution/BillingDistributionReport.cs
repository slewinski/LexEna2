namespace LexEnaReporting.BillingDistribution
{
    /// <summary>
    /// A read-only snapshot of one package allocation, rendered by the existing
    /// Telerik report service and its PDF/Excel export extensions.
    /// </summary>
    public partial class BillingDistributionReport : Telerik.Reporting.Report
    {
        public BillingDistributionReport()
        {
            InitializeComponent();
        }
    }
}
