namespace Terrakube;

internal static class Sample
{
    public static readonly Project[] Projects = new string[] { "app-services", "drift-detection", "eks-platform", "finops-workloads", "platform-data", "platform-foundation", "sandbox-chaos", "Unassigned workspaces" }
        .Select((name, i) => new Project(i == 7 ? "simple" : "demo", i == 7 ? "simple" : "simple-aws-emulator", i == 7 ? "unassigned" : i.ToString(), name)).ToArray();

    public static Snapshot Snapshot()
    {
        Run R(int p, string name, int n, string state, Changes? plan = null) => new(Projects[p], name, name, n == 0 ? null : n.ToString(), state, n == 0 ? null : DateTimeOffset.UtcNow.AddMinutes(n - 23), plan, "Compliant");
        return new([
            R(6,"10-chaos-opa-hard-fail",22,"Failed") with{Compliance="Non-compliant"},
            R(6,"09-chaos-apply-fail",21,"Running",new(5,0,0)),
            R(6,"08-chaos-plan-fail",20,"Failed"),
            R(1,"14-drift-scheduled-custom",19,"Completed",new(0,0,0)) with{Drift="clean"},
            R(3,"07-finops-cost-demo",18,"Completed",new(6,0,0)),
            R(4,"04-platform-rds",17,"Queued") with { Compliance = "Unknown" },
            R(4,"02-platform-storage",16,"Completed",new(4,0,0)),
            R(0,"06-app-ec2-service",15,"Completed",new(2,0,0)),
            R(0,"03-app-workload",14,"Completed",new(4,0,0)),
            R(2,"05-eks-core-cluster",13,"Awaiting approval",new(4,0,0)),
            R(5,"01-platform-network",12,"Completed",new(5,0,0)),
            R(1,"15-drift-auto-pause-error",11,"Failed") with{Paused=true,Failures=5},
            R(1,"13-drift-auto-remediate",6,"Completed") with{Drift="clean"},
            R(1,"12-drift-manual-remediate",4,"Completed",new(1,2,0)) with{Drift="drifted",DriftChanges=new(1,2,0),DriftJob="4"},
            R(6,"11-chaos-approval-gate",0,"Never executed"),R(7,"sample_simple",0,"Never executed")
        ], []);
    }
    public static Details Context(Run r) => new(r.Active ? "No result" : r.PolicyAlert ? "FAILED" : "PASSED", r.Id == "18" ? "USD 120.00 → 165.20 / mo   (+45.20)" : null);
}
