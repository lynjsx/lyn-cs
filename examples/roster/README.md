# ShiftGrid — Hospital Employee Shift Roster & Scheduling (`examples/roster`)

Standard Lyn C# clinical workforce scheduling & overtime compliance app built 100% in `.lyncs` + C# with zero custom JavaScript.

## Run Locally

```bash
./bin/lyncs serve examples/roster --admin --port 8087
./bin/lyncs list examples/roster
```

- **Weekly Schedule Grid:** http://127.0.0.1:8087/ (`?dept=ER`, Open Pool shift claim, Add Shift modal with `zIndexNext("modal")`, live overtime `>40h` compliance bars)
- **Swaps & Time Off Approvals:** http://127.0.0.1:8087/requests (`?tab=pending|swaps|timeoff|all`, automatic shift reassignment on swap approval)
- **Staff Directory & Certifications:** http://127.0.0.1:8087/staff
- **Lyn Studio:** http://127.0.0.1:8087/_lyn/studio
- **Admin Console:** http://127.0.0.1:8087/_lyn/admin
