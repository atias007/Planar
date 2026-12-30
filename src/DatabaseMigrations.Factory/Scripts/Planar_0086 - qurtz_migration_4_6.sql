--
-- Quartz.NET schema migration -- add the execution history lookup indexes
--
-- Introduced in Quartz.NET 4.6.0 (#4072)
--
-- SQL Server only. Run the file matching your database; the other dialects live
-- alongside this one in the same folder.
--
-- STATUS
--   4.6  OPTIONAL, performance only. A store configured with
--        UsePersistentStore(s => s.UseExecutionHistory()) runs without them; they turn a
--        read of one firing's outcome, or of one trigger's history, from a scan into a seek.
--
--        Safe on a database without QRTZ_EXECUTION_HISTORY: each statement checks for the
--        table, and for the index, before it creates anything, and changes nothing there.
--
--        A history created before 4.4 needs ../4.4/add_execution_outcome_sqlServer.sql first:
--        FIRE_INSTANCE_ID is one of its columns.
--
--        Safe under a mixed cluster: an index changes a statement's plan, never its result.
--
--   3.x  Not applicable.
--
-- IDX_QRTZ_EH_FIRE_INST is (SCHED_NAME, FIRE_INSTANCE_ID): the read a caller holding a
-- firing's id makes for its outcome, ExecutionHistoryQuery.FireInstanceId. Without it that
-- read scans every row of the scheduler the age bound keeps.
--
-- IDX_QRTZ_EH_TRIG_TIME is (SCHED_NAME, TRIGGER_GROUP, TRIGGER_NAME, FIRED_TIME), the twin of
-- IDX_QRTZ_EH_JOB_TIME: ExecutionHistoryQuery.Trigger, read newest first. Without it a page
-- of a trigger that fires rarely reads the scheduler's rows until it is full.
--
-- The history is bounded by ExecutionHistoryOptions, so both build in moments. Each costs one
-- more index write per recorded run.
--
-- Replace 'QRTZ_' with your configured table prefix if different.
-- Every statement checks first, so this script is safe to run more than once.
--
-- !! FIRST RUN IN TEST ENVIRONMENT AGAINST A COPY OF YOUR PRODUCTION DATABASE !!
--

-- === The indexes a lookup by firing and by trigger read ===

IF OBJECT_ID(N'[dbo].[QRTZ_EXECUTION_HISTORY]', N'U') IS NOT NULL
   AND NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = 'IDX_QRTZ_EH_FIRE_INST' AND object_id = OBJECT_ID('dbo.QRTZ_EXECUTION_HISTORY'))
BEGIN
  CREATE INDEX [IDX_QRTZ_EH_FIRE_INST] ON [dbo].[QRTZ_EXECUTION_HISTORY](SCHED_NAME, FIRE_INSTANCE_ID);
END
GO

IF OBJECT_ID(N'[dbo].[QRTZ_EXECUTION_HISTORY]', N'U') IS NOT NULL
   AND NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = 'IDX_QRTZ_EH_TRIG_TIME' AND object_id = OBJECT_ID('dbo.QRTZ_EXECUTION_HISTORY'))
BEGIN
  CREATE INDEX [IDX_QRTZ_EH_TRIG_TIME] ON [dbo].[QRTZ_EXECUTION_HISTORY](SCHED_NAME, TRIGGER_GROUP, TRIGGER_NAME, FIRED_TIME);
END
GO

--
-- Quartz.NET schema migration -- add the fired trigger interrupt column
--
-- Introduced in Quartz.NET 4.6.0 (#4071)
--
-- SQL Server only. Run the file matching your database; the other dialects live
-- alongside this one in the same folder.
--
-- STATUS
--   4.6  REQUIRED. A 4.6 node writes this column when an interrupt is asked of a firing
--        another node runs, and reads it for its own firings at every check-in, so it
--        refuses to start against a database without it.
--
--        Safe to run while 4.5 nodes are still up: the column is nullable with no default,
--        so every existing row is already valid, and a 4.5 node never names it. A request
--        for a firing a 4.5 node runs is recorded and never answered; a 4.6 node says so
--        once per such node. Roll every node before relying on a cluster-wide interrupt.
--
--   4.1  Run ../4.2/add_continuations_sqlServer.sql first on a database created by
--        4.0 or 4.1, and every later required migration.
--
--   3.x  Not applicable. Upgrading from 3.x means running
--        ../4.0/schema_30_to_40_upgrade_sqlServer.sql and every later migration first;
--        this file is what 4.6 adds on top of them.
--
-- INTERRUPT_REQUESTED_TIME is when an interrupt of the firing was requested from a node
-- other than the one running it, in ticks like FIRED_TIME. NULL is a firing nobody asked
-- to interrupt. The row is deleted when the firing completes, as it always was, so a
-- request never outlives its firing.
--
-- The node running the firing reads the requests on its own rows at every check-in and
-- cancels each job's token, as a local interrupt does: a request lands within one
-- check-in interval.
--
-- No index is added. The read filters SCHED_NAME and INSTANCE_NAME, which
-- IDX_QRTZ_FT_INST_JOB_REQ_RCVRY already leads with, and one node's rows are the firings
-- it holds: at most its thread count plus one acquisition batch.
--
-- Replace 'QRTZ_' with your configured table prefix if different.
-- Every statement checks first, so this script is safe to run more than once.
--
-- !! FIRST RUN IN TEST ENVIRONMENT AGAINST A COPY OF YOUR PRODUCTION DATABASE !!
--

IF COL_LENGTH('QRTZ_FIRED_TRIGGERS','INTERRUPT_REQUESTED_TIME') IS NULL
BEGIN
  ALTER TABLE [dbo].[QRTZ_FIRED_TRIGGERS] ADD [INTERRUPT_REQUESTED_TIME] bigint NULL;
END
GO

--
-- Quartz.NET schema migration -- add the scheduler version column
--
-- Introduced in Quartz.NET 4.6.0 (#4067)
--
-- SQL Server only. Run the file matching your database; the other dialects live
-- alongside this one in the same folder.
--
-- STATUS
--   4.6  REQUIRED. A 4.6 node writes this column at every check-in and reads it for every
--        live node, so it refuses to start against a database without it.
--
--        Safe to run while 4.5 nodes are still up: the column is nullable with no default,
--        so every existing row is already valid, and a 4.5 node never names it. A 4.5
--        node's row therefore reads NULL, which a 4.6 node reads as 'older than 4.6'.
--
--        Run it, then roll every node to 4.6. A 4.6 node keeps taking TRIGGER_ACCESS for
--        every firing round while any live row reads NULL or a version below 4.6, and goes
--        lock-free on its next check-in after the last such row ages out. Nothing has to be
--        configured for the rollout; the column is what coordinates it.
--
--   4.1  Run ../4.2/add_continuations_sqlServer.sql first on a database created by
--        4.0 or 4.1, and every later required migration.
--
--   3.x  Not applicable. Upgrading from 3.x means running
--        ../4.0/schema_30_to_40_upgrade_sqlServer.sql and every later migration first;
--        this file is what 4.6 adds on top of them.
--
-- QUARTZ_VERSION is the Quartz version the node runs, as major.minor.patch ('4.6.0'),
-- written with LAST_CHECKIN_TIME at every check-in. NULL is a node older than 4.6, or a
-- row an older node inserted. A node's first check-in recovers and deletes its own stale
-- row before it writes a fresh one, so a node downgraded under the same instance id never
-- keeps a newer stamp.
--
-- A 4.6 node fires a round of triggers whose jobs allow concurrent execution without the
-- cluster's TRIGGER_ACCESS lock only while every live row -- one not past its check-in
-- failure threshold -- carries 4.6 or later. The lock is what kept a 4.5 node's misfire
-- and edit writes from landing over such a round, and a 4.6 node cannot guard writes it
-- does not make.
--
-- No index is added. The column is read with the rest of the row, which the check-in
-- already reads, and never searched on.
--
-- Replace 'QRTZ_' with your configured table prefix if different.
-- Every statement checks first, so this script is safe to run more than once.
--
-- !! FIRST RUN IN TEST ENVIRONMENT AGAINST A COPY OF YOUR PRODUCTION DATABASE !!
--

IF COL_LENGTH('QRTZ_SCHEDULER_STATE','QUARTZ_VERSION') IS NULL
BEGIN
  ALTER TABLE [dbo].[QRTZ_SCHEDULER_STATE] ADD [QUARTZ_VERSION] nvarchar(20) NULL;
END
GO


--
-- Quartz.NET schema migration -- add the trigger misfire threshold column
--
-- Introduced in Quartz.NET 4.6.0 (#4070)
--
-- SQL Server only. Run the file matching your database; the other dialects live
-- alongside this one in the same folder.
--
-- STATUS
--   4.6  REQUIRED. A 4.6 node reads and writes this column on every trigger it stores,
--        and its misfire scan and acquisition compare against it, so it refuses to start
--        against a database without it.
--
--        Safe to run while 4.5 nodes are still up: the column is nullable with no default,
--        so every existing row is already valid, and a 4.5 node never names it. What a
--        4.5 node cannot do is honour a threshold -- it judges every trigger by the store's
--        MisfireThreshold -- so migrate, roll every node, and only then give a trigger a
--        threshold of its own.
--
--   4.1  Run ../4.2/add_continuations_sqlServer.sql first on a database created by
--        4.0 or 4.1, and every later required migration.
--
--   3.x  Not applicable. Upgrading from 3.x means running
--        ../4.0/schema_30_to_40_upgrade_sqlServer.sql and every later migration first;
--        this file is what 4.6 adds on top of them.
--
-- MISFIRE_THRESHOLD is the trigger's own misfire threshold in milliseconds: how late it
-- may fire before its misfire instruction applies. NULL is the store's MisfireThreshold,
-- which is what every row a node older than 4.6 writes reads as. A 4.5 node that updates
-- a row leaves the column as it found it, because it never names it.
--
-- No index is added. The misfire scan and acquisition range over IDX_QRTZ_T_NFT_ST on
-- NEXT_FIRE_TIME as before, and read this column as a residual beside it.
--
-- Replace 'QRTZ_' with your configured table prefix if different.
-- Every statement checks first, so this script is safe to run more than once.
--
-- !! FIRST RUN IN TEST ENVIRONMENT AGAINST A COPY OF YOUR PRODUCTION DATABASE !!
--

IF COL_LENGTH('QRTZ_TRIGGERS','MISFIRE_THRESHOLD') IS NULL
BEGIN
  ALTER TABLE [dbo].[QRTZ_TRIGGERS] ADD [MISFIRE_THRESHOLD] bigint NULL;
END
GO