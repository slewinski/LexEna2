using System;
using System.Data;
using System.Data.Objects;
using System.Data.SqlClient;

namespace LexEnaTrs.Web
{
    public partial class LexEnaMeritumDomainService
    {
        // ExecuteStoreQuery<T> implicitly loads the caller's assembly into OSpace,
        // even for scalar results. ExecuteStoreCommand with output parameters does
        // not materialize CLR entities and retains the existing EF transaction.
        // In .NET 4 its underlying StoreTransaction is not a public API.
        private static int ExecuteBillingStoreInt(ObjectContext context, string sql)
        {
            if (context == null) throw new ArgumentNullException("context");
            var result = new SqlParameter("@billingResult", SqlDbType.Int)
            {
                Direction = ParameterDirection.Output
            };
            context.ExecuteStoreCommand(sql, result);
            if (!(result.Value is int))
                throw new InvalidOperationException("Nie otrzymano wyniku kontroli schematu Wieny.");
            return (int)result.Value;
        }
    }
}
