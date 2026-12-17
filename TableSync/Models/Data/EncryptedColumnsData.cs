namespace TableSync.Models.Data
{
    public static class EncryptedColumnsData
    {
        public static Dictionary<string, List<string>> Columns = new()
    {
        {
            "EmployeeDetails",
            new List<string>
            {
                "SSN",
                "PayRate",
                "Salary",
                "AnnualSalary"
            }
        },
        {
            "EmployeePayDetails",
            new List<string>
            {
                "GrossPay",
                "Deductions",
                "NetPay"
            }
        },
        {
            "Dependents",
            new List<string>
            {
                "SSN"
            }
        }
    };
    }
}
