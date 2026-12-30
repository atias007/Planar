--
-- Quartz.NET schema migration -- add the continuation columns
--
-- Introduced in Quartz.NET 4.2.0 (#3805)
--
-- SQL Server only. Run the file matching your database; the other dialects live
-- alongside this one in the same folder.
--
-- STATUS
--   4.2  REQUIRED. A 4.2 node reads and writes these three columns on every trigger
--        it stores, so it refuses to start against a database without them.
--
--        Safe to run while 4.0 and 4.1 nodes are still up: the columns are nullable
--        with no default, so every existing row is already valid, and those nodes
--        never read them. What a 4.0 or 4.1 node cannot do is settle a continuation,
--        so migrate, roll every node, and only then start scheduling them.
--
--   3.x  Not applicable. Upgrading from 3.x means running
--        ../4.0/schema_30_to_40_upgrade_sqlServer.sql first; this file is what 4.2 adds
--        on top of it.
--
-- A continuation is a trigger that waits, in the store, for another trigger's
-- firing to end. It is held in the new TRIGGER_STATE value 'AWAITING' and is never
-- acquired while it is there; the parent's completion settles it inside the
-- parent's own transaction, so whichever node ran the parent is the node that
-- releases it and a crash cannot lose one.
--
-- CONTINUES_TRIGGER_NAME and CONTINUES_TRIGGER_GROUP name the trigger waited for;
-- they carry the same declaration as TRIGGER_NAME and TRIGGER_GROUP, made
-- nullable, because what they hold is a trigger key.
--
-- CONTINUATION_CONDITION is the integer of the ContinuationCondition flags that
-- release the wait: 1 OnSuccess, 2 OnFailure, 4 OnCancellation, 8 OnVeto, and
-- 15 OnAnyOutcome. A row that names a parent but has no condition reads as 15.
--
-- No index is added. The settlement lookup filters SCHED_NAME and TRIGGER_STATE by
-- equality, which is what IDX_QRTZ_T_NFT_ST already leads with, and 'AWAITING' is a
-- small partition even of a schedule that uses continuations heavily. Measure
-- before adding one.
--
-- ALL THREE COLUMNS MUST BE ADDED TOGETHER.
--
-- Replace 'QRTZ_' with your configured table prefix if different.
-- Every statement checks first, so this script is safe to run more than once.
--
-- !! FIRST RUN IN TEST ENVIRONMENT AGAINST A COPY OF YOUR PRODUCTION DATABASE !!
--

IF COL_LENGTH('QRTZ_TRIGGERS','CONTINUES_TRIGGER_NAME') IS NULL
BEGIN
  ALTER TABLE [dbo].[QRTZ_TRIGGERS] ADD [CONTINUES_TRIGGER_NAME] nvarchar(150) NULL;
END
GO

IF COL_LENGTH('QRTZ_TRIGGERS','CONTINUES_TRIGGER_GROUP') IS NULL
BEGIN
  ALTER TABLE [dbo].[QRTZ_TRIGGERS] ADD [CONTINUES_TRIGGER_GROUP] nvarchar(150) NULL;
END
GO

IF COL_LENGTH('QRTZ_TRIGGERS','CONTINUATION_CONDITION') IS NULL
BEGIN
  ALTER TABLE [dbo].[QRTZ_TRIGGERS] ADD [CONTINUATION_CONDITION] int NULL;
END
GO

--
-- Quartz.NET schema migration -- add the execution history tables
--
-- Introduced in Quartz.NET 4.2.0 (#3771)
--
-- SQL Server only. Run the file matching your database; the other dialects live
-- alongside this one in the same folder.
--
-- STATUS
--   4.2  OPTIONAL. Only a store configured with
--        UsePersistentStore(s => s.UseExecutionHistory()) reads or writes these two
--        tables, and such a store refuses to start without them. Every other scheduler
--        ignores them, so running this file changes nothing until the history is turned
--        on -- and not running it costs nothing while it is off.
--
--        Safe under a mixed cluster, in either direction: a 4.0 or 4.1 node cannot see
--        these tables at all, and a 4.2 node without UseExecutionHistory() neither writes
--        nor reads them. Nodes that do write share one history, which is the point.
--
--   3.x  Not applicable. Upgrading from 3.x means running
--        ../4.0/schema_30_to_40_upgrade_sqlServer.sql first; this file is what 4.2 adds
--        on top of it.
--
-- QRTZ_EXECUTION_HISTORY records what a scheduler ran: which node ran it, which job and
-- trigger, when it fired, how long it took, whether it threw and what it said. RUN_TIME is
-- in ticks (100 ns), the unit every instant in this schema is already stored in.
--
-- QRTZ_MISFIRE_HISTORY records what it missed: the trigger, the node that noticed, when it
-- was noticed and the firing that was missed. Nothing ran, so there is no duration and no
-- outcome -- which is why this is a second table rather than a kind column that would leave
-- half of every row null.
--
-- Neither table has a foreign key. A history row outlives the trigger and the job it names,
-- which is the whole point of keeping one, and nothing else in the schema references these
-- tables -- so creating them changes nothing about how the rest of the store behaves.
--
-- ENTRY_ID is written by the store, exactly as QRTZ_FIRED_TRIGGERS.ENTRY_ID is: no dialect
-- here spells an identity column the same way, and nothing reads the number.
--
-- The store keeps both tables trimmed itself, to ExecutionHistoryOptions.Retention (24 hours
-- by default) and MaxEntriesPerScheduler (2,000). The two indexes on each table are what the
-- sweep and the dashboard's node filter read; a search by job or trigger name is a scan.
--
-- Replace 'QRTZ_' with your configured table prefix if different.
-- Every statement checks first, so this script is safe to run more than once.
--
-- !! FIRST RUN IN TEST ENVIRONMENT AGAINST A COPY OF YOUR PRODUCTION DATABASE !!
--

-- === 1. QRTZ_EXECUTION_HISTORY ===

IF OBJECT_ID(N'[dbo].[QRTZ_EXECUTION_HISTORY]', N'U') IS NULL
BEGIN
  CREATE TABLE [dbo].[QRTZ_EXECUTION_HISTORY] (
    SCHED_NAME nvarchar(120) NOT NULL,
    ENTRY_ID nvarchar(140) NOT NULL,
    INSTANCE_NAME nvarchar(200) NOT NULL,
    JOB_NAME nvarchar(150) NOT NULL,
    JOB_GROUP nvarchar(150) NOT NULL,
    TRIGGER_NAME nvarchar(150) NOT NULL,
    TRIGGER_GROUP nvarchar(150) NOT NULL,
    FIRED_TIME bigint NOT NULL,
    RUN_TIME bigint NOT NULL,
    SUCCEEDED bit NOT NULL,
    ERROR_MESSAGE nvarchar(1000) NULL,
    RETRY_ATTEMPT int NOT NULL DEFAULT 0,
    RETRY_SCHEDULED bit NOT NULL DEFAULT 0,
    CONSTRAINT PK_QRTZ_EXECUTION_HISTORY PRIMARY KEY (SCHED_NAME,ENTRY_ID)
  );
END
GO

-- === 2. QRTZ_MISFIRE_HISTORY ===

IF OBJECT_ID(N'[dbo].[QRTZ_MISFIRE_HISTORY]', N'U') IS NULL
BEGIN
  CREATE TABLE [dbo].[QRTZ_MISFIRE_HISTORY] (
    SCHED_NAME nvarchar(120) NOT NULL,
    ENTRY_ID nvarchar(140) NOT NULL,
    INSTANCE_NAME nvarchar(200) NOT NULL,
    TRIGGER_NAME nvarchar(150) NOT NULL,
    TRIGGER_GROUP nvarchar(150) NOT NULL,
    JOB_NAME nvarchar(150) NULL,
    JOB_GROUP nvarchar(150) NULL,
    MISFIRE_TIME bigint NOT NULL,
    SCHED_TIME bigint NULL,
    CONSTRAINT PK_QRTZ_MISFIRE_HISTORY PRIMARY KEY (SCHED_NAME,ENTRY_ID)
  );
END
GO

-- === 3. The indexes the history reads ===
-- (SCHED_NAME, <time>) serves both the age query and the retention sweep;
-- (SCHED_NAME, INSTANCE_NAME) serves the node filter.

IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = 'IDX_QRTZ_EH_FIRED_TIME' AND object_id = OBJECT_ID('dbo.QRTZ_EXECUTION_HISTORY'))
BEGIN
  CREATE INDEX [IDX_QRTZ_EH_FIRED_TIME] ON [dbo].[QRTZ_EXECUTION_HISTORY](SCHED_NAME, FIRED_TIME);
END
GO

IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = 'IDX_QRTZ_EH_INST' AND object_id = OBJECT_ID('dbo.QRTZ_EXECUTION_HISTORY'))
BEGIN
  CREATE INDEX [IDX_QRTZ_EH_INST] ON [dbo].[QRTZ_EXECUTION_HISTORY](SCHED_NAME, INSTANCE_NAME);
END
GO

IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = 'IDX_QRTZ_MH_MISFIRE_TIME' AND object_id = OBJECT_ID('dbo.QRTZ_MISFIRE_HISTORY'))
BEGIN
  CREATE INDEX [IDX_QRTZ_MH_MISFIRE_TIME] ON [dbo].[QRTZ_MISFIRE_HISTORY](SCHED_NAME, MISFIRE_TIME);
END
GO

IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = 'IDX_QRTZ_MH_INST' AND object_id = OBJECT_ID('dbo.QRTZ_MISFIRE_HISTORY'))
BEGIN
  CREATE INDEX [IDX_QRTZ_MH_INST] ON [dbo].[QRTZ_MISFIRE_HISTORY](SCHED_NAME, INSTANCE_NAME);
END
GO