--
-- Quartz.NET schema migration -- add the execution due time, start delay, origin and exception type columns
--
-- Introduced in Quartz.NET 4.9.0 (#4333)
--
-- SQL Server only. Run the file matching your database; the other dialects live
-- alongside this one in the same folder.
--
-- STATUS
--   4.9  OPTIONAL, and only for a database that has QRTZ_EXECUTION_HISTORY -- one that
--        ran ../4.2/add_execution_history_sqlServer.sql or was created by 4.2 or later.
--        A store configured with UsePersistentStore(s => s.UseExecutionHistory()) writes
--        these columns with every history row, so it refuses to start without them. No
--        other scheduler reads the table.
--
--        Do NOT run it against a database without QRTZ_EXECUTION_HISTORY: the first
--        statement alters that table, and fails when the table is not there.
--
--        Safe under a mixed cluster: a 4.8 node's history rows name their own columns and
--        leave these NULL, and a 4.8 node never reads them.
--
--   3.x  Not applicable.
--
-- On QRTZ_EXECUTION_HISTORY, when a run was due, how late it started and why it ran:
--   DUE_TIME        when the run was due: the occurrence it serves, so a backfill is due
--                   when its slot was, and a retry when its occurrence was
--   START_DELAY     how late the run's job started, in ticks: from when the attempt was due
--                   until the job was called, the same number
--                   quartz.job.execution.start_delay records
--   ORIGIN          why it ran, the integer of FiringOrigin: 0 schedule, 1 manual, 2 backfill
--   EXCEPTION_TYPE  the full name of the type of what the job threw, cut to 200 characters
-- All four are nullable with no default. A row a 4.8 node wrote leaves them NULL, and the
-- History page shows a dash for a due time and a delay it does not have, no badge for an
-- origin it does not have, and the message alone for a failure whose type it does not have.
--
-- Replace 'QRTZ_' with your configured table prefix if different.
-- Every statement checks first, so this script is safe to run more than once.
--
-- !! FIRST RUN IN TEST ENVIRONMENT AGAINST A COPY OF YOUR PRODUCTION DATABASE !!
--

IF COL_LENGTH('QRTZ_EXECUTION_HISTORY','DUE_TIME') IS NULL
BEGIN
  ALTER TABLE [dbo].[QRTZ_EXECUTION_HISTORY] ADD [DUE_TIME] bigint NULL;
END
GO

IF COL_LENGTH('QRTZ_EXECUTION_HISTORY','START_DELAY') IS NULL
BEGIN
  ALTER TABLE [dbo].[QRTZ_EXECUTION_HISTORY] ADD [START_DELAY] bigint NULL;
END
GO

IF COL_LENGTH('QRTZ_EXECUTION_HISTORY','ORIGIN') IS NULL
BEGIN
  ALTER TABLE [dbo].[QRTZ_EXECUTION_HISTORY] ADD [ORIGIN] int NULL;
END
GO

IF COL_LENGTH('QRTZ_EXECUTION_HISTORY','EXCEPTION_TYPE') IS NULL
BEGIN
  ALTER TABLE [dbo].[QRTZ_EXECUTION_HISTORY] ADD [EXCEPTION_TYPE] nvarchar(200) NULL;
END
GO

--
-- Quartz.NET schema migration -- add the fired trigger occurrence columns
--
-- Introduced in Quartz.NET 4.9.0 (#4272)
--
-- SQL Server only. Run the file matching your database; the other dialects live
-- alongside this one in the same folder.
--
-- STATUS
--   4.9  REQUIRED. A 4.9 node writes these columns when a firing starts, and reads them
--        when it recovers one, so it refuses to start against a database without them.
--
--        Safe to run while 4.8 nodes are still up: the columns are nullable with no default,
--        so every existing row is already valid, and a 4.8 node never names them. A firing
--        a 4.8 node runs recovers at the time its attempt was due with attempt 0, as it
--        always has.
--
--   3.x  Not applicable. Upgrading from 3.x means running
--        ../4.0/schema_30_to_40_upgrade_sqlServer.sql and every later migration first;
--        this file is what 4.9 adds on top of them.
--
-- OCCURRENCE_TIME is the occurrence the firing serves, in ticks like SCHED_TIME: a
-- misfire's original fire time, else the previous fire time the fire set or left alone.
-- RETRY_ATTEMPT is which attempt at that occurrence the firing is. A firing writes
-- both when it starts; a reservation leaves both NULL. SCHED_TIME keeps meaning when
-- the attempt was due.
--
-- A recovery starts its trigger at OCCURRENCE_TIME, or SCHED_TIME when it is NULL, and
-- restores RETRY_ATTEMPT, or 0 when it is NULL, because a 4.8 node writes neither.
--
-- No index is added. The columns are read with the rest of the row, which recovery
-- already reads, and never searched on.
--
-- BOTH COLUMNS MUST BE ADDED TOGETHER.
--
-- Replace 'QRTZ_' with your configured table prefix if different.
-- Every statement checks first, so this script is safe to run more than once.
--
-- !! FIRST RUN IN TEST ENVIRONMENT AGAINST A COPY OF YOUR PRODUCTION DATABASE !!
--

IF COL_LENGTH('QRTZ_FIRED_TRIGGERS','OCCURRENCE_TIME') IS NULL
BEGIN
  ALTER TABLE [dbo].[QRTZ_FIRED_TRIGGERS] ADD [OCCURRENCE_TIME] bigint NULL;
END
GO

IF COL_LENGTH('QRTZ_FIRED_TRIGGERS','RETRY_ATTEMPT') IS NULL
BEGIN
  ALTER TABLE [dbo].[QRTZ_FIRED_TRIGGERS] ADD [RETRY_ATTEMPT] int NULL;
END
GO

--
-- Quartz.NET schema migration -- add the misfire history trigger index
--
-- Introduced in Quartz.NET 4.9.0 (#4479)
--
-- SQL Server only. Run the file matching your database; the other dialects live
-- alongside this one in the same folder.
--
-- STATUS
--   4.9  OPTIONAL, and RECOMMENDED with UsePersistentStore(s => s.UseExecutionHistory()).
--        Such a store runs without it, and it turns a read of one trigger's misfires from
--        a walk of the scheduler's into a seek. The History page reads a trigger's misfires
--        with its backfills, and without the index that read is slower than 4.8's.
--
--        Safe on a database without QRTZ_MISFIRE_HISTORY: the statement checks for the
--        table, and for the index, before it creates anything, and changes nothing there.
--
--        Safe under a mixed cluster: an index changes a statement's plan, never its result.
--
--   3.x  Not applicable.
--
-- IDX_QRTZ_MH_TRIG_TIME is (SCHED_NAME, TRIGGER_GROUP, TRIGGER_NAME, MISFIRE_TIME), the twin of
-- IDX_QRTZ_EH_TRIG_TIME: MisfireHistoryQuery.Trigger, read newest first, with or without the
-- trigger's backfills. Without it a page of one trigger's misfires reads the scheduler's
-- misfires by time until the page is full, and its count reads every one of them.
--
-- The misfire history is bounded by its retention, and the index costs one more write per
-- recorded misfire. On a large table, SQL Server builds it offline, so writes to the table
-- wait until it is built, unless you add WITH (ONLINE = ON) on an edition that has it;
-- MySQL builds it in place and lets writes through.
--
-- Replace 'QRTZ_' with your configured table prefix if different.
-- Every statement checks first, so this script is safe to run more than once.
--
-- !! FIRST RUN IN TEST ENVIRONMENT AGAINST A COPY OF YOUR PRODUCTION DATABASE !!
--

-- === The index a read of one trigger's misfires seeks on ===

IF OBJECT_ID(N'[dbo].[QRTZ_MISFIRE_HISTORY]', N'U') IS NOT NULL
   AND NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = 'IDX_QRTZ_MH_TRIG_TIME' AND object_id = OBJECT_ID('dbo.QRTZ_MISFIRE_HISTORY'))
BEGIN
  CREATE INDEX [IDX_QRTZ_MH_TRIG_TIME] ON [dbo].[QRTZ_MISFIRE_HISTORY](SCHED_NAME, TRIGGER_GROUP, TRIGGER_NAME, MISFIRE_TIME);
END
GO

--
-- Quartz.NET schema migration -- add QRTZ_TRIGGER_STATUS
--
-- Introduced in Quartz.NET 4.9.0 (#4243)
--
-- SQL Server only. Run the file matching your database; the other dialects live
-- alongside this one in the same folder.
--
-- STATUS
--   4.9  OPTIONAL. Only UsePersistentStore(s => s.UseExecutionHistory()) reads or writes
--        it, and a store configured so refuses to start without it. No other scheduler
--        touches it.
--
--        Safe under a mixed cluster: a 4.8 node never touches it, so it counts only 4.9
--        nodes' firings until every node is 4.9.
--
--   4.4  A database without QRTZ_JOB_STATUS also needs
--        ../4.4/add_execution_outcome_sqlServer.sql to keep its history in the database.
--
--   3.x  Not applicable.
--
-- QRTZ_TRIGGER_STATUS keeps one row per trigger, with QRTZ_JOB_STATUS's columns: its first
-- and last firing, the last run's result, summary, run time and node, when it last
-- succeeded and last failed, and three counters. The store writes it with each history
-- row, in the same transaction, after the job's row, from every firing of the trigger's
-- own key but one after which the trigger is finalized: a one-off, the last firing of a
-- series, a manual run, a backfill and a recovery leave no row.
--
-- It has no foreign key: a 4.8 node deleting a trigger must not trip on a row it has
-- never heard of. The history's sweep deletes the row of a trigger that is gone once its
-- last run is older than the longest retention. The primary key is its only index.
--
-- Replace 'QRTZ_' with your configured table prefix if different.
-- Every statement checks first, so this script is safe to run more than once.
--
-- !! FIRST RUN IN TEST ENVIRONMENT AGAINST A COPY OF YOUR PRODUCTION DATABASE !!
--

IF OBJECT_ID(N'[dbo].[QRTZ_TRIGGER_STATUS]', N'U') IS NULL
BEGIN
  CREATE TABLE [dbo].[QRTZ_TRIGGER_STATUS] (
    SCHED_NAME nvarchar(120) NOT NULL,
    TRIGGER_GROUP nvarchar(150) NOT NULL,
    TRIGGER_NAME nvarchar(150) NOT NULL,
    FIRST_FIRED_TIME bigint NOT NULL,
    LAST_FIRED_TIME bigint NOT NULL,
    LAST_RESULT int NOT NULL,
    LAST_RUN_TIME bigint NOT NULL,
    LAST_INSTANCE_NAME nvarchar(200) NOT NULL,
    LAST_ENTRY_ID nvarchar(140) NULL,
    LAST_SUMMARY nvarchar(1000) NULL,
    LAST_SUCCESS_TIME bigint NULL,
    LAST_FAILURE_TIME bigint NULL,
    LAST_FAILURE_MESSAGE nvarchar(1000) NULL,
    CONSECUTIVE_FAILURES int NOT NULL DEFAULT 0,
    RUN_COUNT bigint NOT NULL DEFAULT 0,
    FAILURE_COUNT bigint NOT NULL DEFAULT 0,
    CONSTRAINT PK_QRTZ_TRIGGER_STATUS PRIMARY KEY (SCHED_NAME,TRIGGER_GROUP,TRIGGER_NAME)
  );
END
GO

