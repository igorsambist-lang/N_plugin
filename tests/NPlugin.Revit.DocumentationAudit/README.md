# Revit 2026 documentation integration audit

Build the Revit 2026 Release project first, then build this test project. The audit is an external application intended for a distinct test instance of Revit 2026. Set the following environment variables for that Revit process:

- `NPLUGIN_DOCUMENTATION_AUDIT_MODEL` — path to a disposable RVT copy containing real MEP elements.
- `NPLUGIN_DOCUMENTATION_AUDIT_OUTPUT` — a writable, separate folder for logs, temporary fixture RVT and exported PNGs.
- NPLUGIN_DOCUMENTATION_AUDIT_DIMENSIONS_ONLY=1 — optional; run only the native dimensioning and grid scenarios.
- NPLUGIN_DOCUMENTATION_AUDIT_EQUIPMENT_ONLY=1 — optional with dimensions-only; run the separate two-direction equipment scenario.
- NPLUGIN_DOCUMENTATION_AUDIT_PARALLEL_ONLY=1 — optional with dimensions-only; skip whole-plan topology and equipment checks, perform repeated mounting and chain stability checks.
- `NPLUGIN_DOCUMENTATION_AUDIT_DENSE_ONLY=1` — run four views of the same real plan fragment at 1:100 and 1:200 with independent and combined parallel dimensioning. Export PNG and independently estimate text-to-text and text-to-other-dimension intersections, as well as the placement model-crossing score. Use the same compiled audit with the prior plugin build for a comparable baseline.
- `NPLUGIN_DOCUMENTATION_AUDIT_REAL_LINKS=<folder>` — use local copies of `Donskaya_PD_AR.rvt` and `Donskaya_PD_ST.rvt` for the separate coordination-source scenario. Matching existing link instances retain their transforms; otherwise new instances are inserted by origin. The test logs source contents, visibility, native references by link and repeated results. The document is closed without saving.
- `NPLUGIN_DOCUMENTATION_AUDIT_REAL_STRUCTURE_ONLY=1` — with the real-link directory, select only the structural model and a smaller area near a real column and route. Review native wall, grid and column reference counts separately. If the general run yields no column reference, run an additional column-only scenario.

Register `NPlugin.Revit.DocumentationAudit.PlanAudit` as a temporary application add-in using the compiled audit assembly. Ensure the production NPlugin DLL is not loaded in that test process, otherwise the assembly identity can cause the wrong build to be tested. Restore the ordinary add-in registration after the session. Use the one-time load option if Revit prompts for local unsigned test code.

The audit opens the supplied document detached when workshared, creates duplicate views, tests plan annotation modes at 1:50/1:100/1:200, records native dimension results and renders PNGs. If there are no available model links, it creates a small temporary linked model containing a wall and grids and transforms the link relative to a genuine visible MEP run. The audit closes the source copy without saving, while the synthetic reference fixture is saved under the output folder. The `finished.txt` marker indicates that the audit ended, not that all scenarios passed; check `plan-audit.log` for per-scenario results, exceptions, actual dimension values and linked references.

The independently built plugin is not installed by this test. The test project does not participate in the production solution or installer.
