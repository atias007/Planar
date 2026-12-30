using Planar.Job;

var tester = new BaseJobTester();

const string helloWorldJson = """
    {"JobSettings":{},"MergedJobDataMap":{},"FireInstanceId":"Default744706960825","FireTime":"2026-12-29T12:50:24.7550869+00:00","NextFireTime":null,"ScheduledFireTime":"2026-12-29T12:50:24.7264045+00:00","PreviousFireTime":null,"Recovering":false,"RefireCount":0,"JobPort":206,"JobFailOverPort":2306,"JobDetails":{"Key":{"Name":"HelloWorld","Group":"Demo"},"Id":"zhufarzzg2g","Description":"Demo Hello World Job","JobDataMap":{"__Job_Id":"zhufarzzg2g"},"Durable":true,"PersistJobDataAfterExecution":true,"ConcurrentExecutionDisallowed":true,"RequestsRecovery":true},"TriggerDetails":{"Key":{"Name":"MT_3961014524629118536","Group":"DEFAULT"},"Description":null,"Id":"","CalendarName":null,"TriggerDataMap":{"QRTZ_MANUAL_TRIGGER":"true","QRTZ_TRACEPARENT":"00-2efc9b45d8c49134482b98ea73fc507d-8a295bec67984781-02"},"FinalFireTime":"2026-12-29T12:50:24.7264045+00:00","EndTime":null,"StartTime":"2026-12-29T12:50:24.7264045+00:00","Priority":5,"HasRetry":false,"IsRetryTrigger":false,"IsLastRetry":null,"RetryNumber":null,"MaxRetries":null,"RetrySpan":null,"Timeout":"02:00:00"},"Environment":"Development"}
    """;

await tester.TestExecute(helloWorldJson);