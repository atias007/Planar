--
-- Quartz.NET schema migration -- add the execution log column
--
-- Introduced in Quartz.NET 4.3.0 (#3874)
--
-- SQL Server only. Run the file matching your database; the other dialects live
-- alongside this one in the same folder.
--
-- STATUS
--   4.3  OPTIONAL, and only for a database that has QRTZ_EXECUTION_HISTORY -- one that
--        ran ../4.2/add_execution_history_sqlServer.sql or was created by 4.2 or later.
--        A store configured with UsePersistentStore(s => s.UseExecutionHistory()) writes
--        this column with every history row, so it refuses to start without it. No other
--        scheduler reads that table.
--
--        Do NOT run it against a database without QRTZ_EXECUTION_HISTORY: the statement
--        alters that table, and fails when the table is not there.
--
--        Safe under a mixed cluster: a 4.2 node's history rows name their own columns and
--        leave this one NULL, which reads as nothing captured.
--
--   3.x  Not applicable.
--
-- EXECUTION_LOG holds the log lines a job wrote while it ran, captured by
-- UseExecutionLogCapture() and bounded by ExecutionLogCaptureOptions -- 200 lines and
-- 16 KB by default. It is NULL for an execution that logged nothing and for every
-- execution of a scheduler that does not capture.
--
-- The history listing never selects it; only the read of one entry does, so a page of
-- history costs what it did before.
--
-- Replace 'QRTZ_' with your configured table prefix if different.
-- Every statement checks first, so this script is safe to run more than once.
--
-- !! FIRST RUN IN TEST ENVIRONMENT AGAINST A COPY OF YOUR PRODUCTION DATABASE !!
--

IF COL_LENGTH('QRTZ_EXECUTION_HISTORY','EXECUTION_LOG') IS NULL
BEGIN
  ALTER TABLE [dbo].[QRTZ_EXECUTION_HISTORY] ADD [EXECUTION_LOG] nvarchar(max) NULL;
END
GO

--
-- Quartz.NET schema migration -- add the fire progress columns
--
-- Introduced in Quartz.NET 4.3.0 (#3874)
--
-- SQL Server only. Run the file matching your database; the other dialects live
-- alongside this one in the same folder.
--
-- STATUS
--   4.3  REQUIRED. A 4.3 node writes these two columns when a running job reports its
--        progress and reads them whenever it lists what is executing, so it refuses to
--        start against a database without them.
--
--        Safe to run while 4.2 nodes are still up: the columns are nullable with no
--        default, so every existing row is already valid, and a 4.2 node never names them.
--        A firing a 4.2 node runs reads as one that has reported no progress.
--
--   4.1  Run ../4.2/add_continuations_sqlServer.sql first on a database created by
--        4.0 or 4.1.
--
--   3.x  Not applicable. Upgrading from 3.x means running
--        ../4.0/schema_30_to_40_upgrade_sqlServer.sql and every later migration first;
--        this file is what 4.3 adds on top of them.
--
-- PROGRESS is the percentage, 0 to 100, a running job last passed to
-- IJobExecutionContext.ReportProgress; PROGRESS_MESSAGE is the message it passed with it,
-- truncated to 250 characters. The scheduler writes them at most once a second per firing
-- and only when they change, by ENTRY_ID -- the row belongs to the node writing it, so no
-- lock is taken. The row is deleted when the firing completes, as it always was.
--
-- No index is added. The write is by primary key, and the read is the fire-instance listing,
-- which already reads this table.
--
-- BOTH COLUMNS MUST BE ADDED TOGETHER.
--
-- Replace 'QRTZ_' with your configured table prefix if different.
-- Every statement checks first, so this script is safe to run more than once.
--
-- !! FIRST RUN IN TEST ENVIRONMENT AGAINST A COPY OF YOUR PRODUCTION DATABASE !!
--

IF COL_LENGTH('QRTZ_FIRED_TRIGGERS','PROGRESS') IS NULL
BEGIN
  ALTER TABLE [dbo].[QRTZ_FIRED_TRIGGERS] ADD [PROGRESS] int NULL;
END
GO

IF COL_LENGTH('QRTZ_FIRED_TRIGGERS','PROGRESS_MESSAGE') IS NULL
BEGIN
  ALTER TABLE [dbo].[QRTZ_FIRED_TRIGGERS] ADD [PROGRESS_MESSAGE] nvarchar(250) NULL;
END
GO

--
-- Quartz.NET schema migration -- add the misfire reason column
--
-- Introduced in Quartz.NET 4.3.0 (#3875)
--
-- SQL Server only. Run the file matching your database; the other dialects live
-- alongside this one in the same folder.
--
-- STATUS
--   4.3  OPTIONAL, and only for a database that has QRTZ_MISFIRE_HISTORY -- one that
--        ran ../4.2/add_execution_history_sqlServer.sql or was created by 4.2 or later.
--        A store configured with UsePersistentStore(s => s.UseExecutionHistory()) writes
--        this column with every misfire row, so it refuses to start without it. No other
--        scheduler reads that table.
--
--        Do NOT run it against a database without QRTZ_MISFIRE_HISTORY: the statement
--        alters that table, and fails when the table is not there.
--
--        Safe under a mixed cluster: a 4.2 node's misfire rows name their own columns and
--        leave this one NULL, which reads as a misfire.
--
--   3.x  Not applicable.
--
-- REASON is the integer of MisfireReason: NULL and 0 are Missed -- the scheduler could
-- not fire the trigger in time and applied its misfire instruction -- and 1 is Overlap:
-- the trigger's OverlapPolicy.Skip dropped the firing because the previous one was still
-- running.
--
-- Replace 'QRTZ_' with your configured table prefix if different.
-- Every statement checks first, so this script is safe to run more than once.
--
-- !! FIRST RUN IN TEST ENVIRONMENT AGAINST A COPY OF YOUR PRODUCTION DATABASE !!
--

IF COL_LENGTH('QRTZ_MISFIRE_HISTORY','REASON') IS NULL
BEGIN
  ALTER TABLE [dbo].[QRTZ_MISFIRE_HISTORY] ADD [REASON] int NULL;
END
GO

--
-- Quartz.NET schema migration -- add the overlap policy column
--
-- Introduced in Quartz.NET 4.3.0 (#3875)
--
-- SQL Server only. Run the file matching your database; the other dialects live
-- alongside this one in the same folder.
--
-- STATUS
--   4.3  REQUIRED. A 4.3 node reads and writes this column on every trigger it stores, so
--        it refuses to start against a database without it.
--
--        Safe to run while 4.2 nodes are still up: the column is nullable with no default,
--        so every existing row is already valid, and a 4.2 node never names it. What a 4.2
--        node cannot do is honour a policy -- it fires every trigger as Default does -- so
--        migrate, roll every node, and only then give a trigger an overlap policy.
--
--   4.1  Run ../4.2/add_continuations_sqlServer.sql first on a database created by
--        4.0 or 4.1.
--
--   3.x  Not applicable. Upgrading from 3.x means running
--        ../4.0/schema_30_to_40_upgrade_sqlServer.sql and every later migration first;
--        this file is what 4.3 adds on top of them.
--
-- OVERLAP_POLICY is the integer of the trigger's OverlapPolicy: what happens when a
-- firing comes due while an earlier firing of the same trigger is still running.
-- NULL and 0 are Default, 1 Skip, 2 BufferOne, 3 CancelPrevious, 4 AllowAll. The store
-- adds 16 to CancelPrevious (19) while a firing that started under another policy may
-- still be running, and clears it once none is.
--
-- No index is added. The column is read with the rest of the trigger's row, never
-- searched on.
--
-- Replace 'QRTZ_' with your configured table prefix if different.
-- Every statement checks first, so this script is safe to run more than once.
--
-- !! FIRST RUN IN TEST ENVIRONMENT AGAINST A COPY OF YOUR PRODUCTION DATABASE !!
--

IF COL_LENGTH('QRTZ_TRIGGERS','OVERLAP_POLICY') IS NULL
BEGIN
  ALTER TABLE [dbo].[QRTZ_TRIGGERS] ADD [OVERLAP_POLICY] int NULL;
END
GO

--
-- Quartz.NET schema migration -- add the pause reason columns
--
-- Introduced in Quartz.NET 4.3.0 (#3879)
--
-- SQL Server only. Run the file matching your database; the other dialects live
-- alongside this one in the same folder.
--
-- STATUS
--   4.3  REQUIRED. A 4.3 node writes these columns whenever it pauses a trigger or a group,
--        so it refuses to start against a database without them.
--
--        Safe to run while 4.2 nodes are still up: the columns are nullable with no default,
--        so every existing row is already valid, and a 4.2 node never names them. A pause a
--        4.2 node makes leaves them NULL, which reads as a pause that gave no reason. A 4.2
--        node's resume leaves a trigger's columns behind, so a 4.3 node reports them only
--        while the trigger is paused -- migrate, and roll every node.
--
--   4.1  Run ../4.2/add_continuations_sqlServer.sql first on a database created by
--        4.0 or 4.1.
--
--   3.x  Not applicable. Upgrading from 3.x means running
--        ../4.0/schema_30_to_40_upgrade_sqlServer.sql and every later migration first;
--        this file is what 4.3 adds on top of them.
--
-- PAUSE_REASON is why the trigger or group was paused, as the caller said it, cut to 250
-- characters. PAUSED_BY is who asked, cut to 200: a user name, or 'quartz:retries-exhausted'
-- when the scheduler paused a trigger whose retries ran out. PAUSED_AT is when, in ticks,
-- as every other instant in this schema is stored.
--
-- A 4.3 node writes all three on every pause, a pause without a reason included, and clears
-- them on a trigger it resumes. A group's row is deleted when the group is resumed, so it
-- takes its columns with it.
--
-- No index is added. The columns are read with the row they are on, never searched on.
--
-- ALL NINE COLUMNS MUST BE ADDED TOGETHER.
--
-- Replace 'QRTZ_' with your configured table prefix if different.
-- Every statement checks first, so this script is safe to run more than once.
--
-- !! FIRST RUN IN TEST ENVIRONMENT AGAINST A COPY OF YOUR PRODUCTION DATABASE !!
--

-- === 1. QRTZ_TRIGGERS ===

IF COL_LENGTH('QRTZ_TRIGGERS','PAUSE_REASON') IS NULL
BEGIN
  ALTER TABLE [dbo].[QRTZ_TRIGGERS] ADD [PAUSE_REASON] nvarchar(250) NULL;
END
GO

IF COL_LENGTH('QRTZ_TRIGGERS','PAUSED_BY') IS NULL
BEGIN
  ALTER TABLE [dbo].[QRTZ_TRIGGERS] ADD [PAUSED_BY] nvarchar(200) NULL;
END
GO

IF COL_LENGTH('QRTZ_TRIGGERS','PAUSED_AT') IS NULL
BEGIN
  ALTER TABLE [dbo].[QRTZ_TRIGGERS] ADD [PAUSED_AT] bigint NULL;
END
GO

-- === 2. QRTZ_PAUSED_TRIGGER_GRPS ===

IF COL_LENGTH('QRTZ_PAUSED_TRIGGER_GRPS','PAUSE_REASON') IS NULL
BEGIN
  ALTER TABLE [dbo].[QRTZ_PAUSED_TRIGGER_GRPS] ADD [PAUSE_REASON] nvarchar(250) NULL;
END
GO

IF COL_LENGTH('QRTZ_PAUSED_TRIGGER_GRPS','PAUSED_BY') IS NULL
BEGIN
  ALTER TABLE [dbo].[QRTZ_PAUSED_TRIGGER_GRPS] ADD [PAUSED_BY] nvarchar(200) NULL;
END
GO

IF COL_LENGTH('QRTZ_PAUSED_TRIGGER_GRPS','PAUSED_AT') IS NULL
BEGIN
  ALTER TABLE [dbo].[QRTZ_PAUSED_TRIGGER_GRPS] ADD [PAUSED_AT] bigint NULL;
END
GO

-- === 3. QRTZ_PAUSED_JOB_GRPS ===

IF COL_LENGTH('QRTZ_PAUSED_JOB_GRPS','PAUSE_REASON') IS NULL
BEGIN
  ALTER TABLE [dbo].[QRTZ_PAUSED_JOB_GRPS] ADD [PAUSE_REASON] nvarchar(250) NULL;
END
GO

IF COL_LENGTH('QRTZ_PAUSED_JOB_GRPS','PAUSED_BY') IS NULL
BEGIN
  ALTER TABLE [dbo].[QRTZ_PAUSED_JOB_GRPS] ADD [PAUSED_BY] nvarchar(200) NULL;
END
GO

IF COL_LENGTH('QRTZ_PAUSED_JOB_GRPS','PAUSED_AT') IS NULL
BEGIN
  ALTER TABLE [dbo].[QRTZ_PAUSED_JOB_GRPS] ADD [PAUSED_AT] bigint NULL;
END
GO