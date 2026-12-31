CREATE TABLE [ClusterNodes](
	[Server] [nvarchar](100) NOT NULL,
	[Port] [int] NOT NULL,
	[InstanceId] [nvarchar](100) NOT NULL,
	[ClusterPort] [int] NOT NULL,
	[JoinDate] [datetime] NOT NULL,
	[HealthCheckDate] [datetime] NOT NULL,
	[MaxConcurrency] [int] NOT NULL,
    PRIMARY KEY  ([Server],[Port]),
    CONSTRAINT [IX_ClusterNodes] UNIQUE ([InstanceId] ASC)
	);

CREATE TABLE [GlobalConfig](
	[Key] [nvarchar](50) NOT NULL,
	[Value] [nvarchar](4000) NULL,
	[Type] [varchar](10) NOT NULL,
	PRIMARY KEY ([Key])
	);

CREATE TABLE [Groups](
	[Id] [INTEGER] PRIMARY KEY AUTOINCREMENT,
	[Name] [nvarchar](50) NOT NULL,
	[AdditionalField1] [nvarchar](500) NULL,
	[AdditionalField2] [nvarchar](500) NULL,
	[AdditionalField3] [nvarchar](500) NULL,
	[AdditionalField4] [nvarchar](500) NULL,
	[AdditionalField5] [nvarchar](500) NULL,
	[Role] [varchar](20) NOT NULL
   );

CREATE TABLE [JobAudit](
	[Id] [INTEGER] PRIMARY KEY AUTOINCREMENT,
	[JobId] [varchar](20) NOT NULL,
	[JobKey] [varchar](101) NOT NULL,
	[DateCreated] [datetime] NOT NULL,
	[Username] [varchar](50) NOT NULL,
	[UserTitle] [nvarchar](101) NOT NULL,
	[Description] [varchar](200) NOT NULL,
	[AdditionalInfo] [nvarchar](4000) NULL
	);

CREATE TABLE [JobInstanceLog](
	[Id] [INTEGER] PRIMARY KEY AUTOINCREMENT,
	[InstanceId] [varchar](250) NOT NULL,
	[JobId] [varchar](20) NOT NULL,
	[JobName] [varchar](50) NOT NULL,
	[JobGroup] [varchar](50) NOT NULL,
	[JobType] [varchar](50) NOT NULL,
	[TriggerId] [varchar](20) NOT NULL,
	[TriggerName] [varchar](50) NOT NULL,
	[TriggerGroup] [varchar](50) NOT NULL,
	[ServerName] [nvarchar](50) NULL,
	[Status] [int] NOT NULL,
	[StatusTitle] [varchar](10) NULL,
	[StartDate] [datetime] NOT NULL,
	[EndDate] [datetime] NULL,
	[Duration] [int] NULL,
	[EffectedRows] [int] NULL,
	[Data] [nvarchar](4000) NULL,
	[Log] [nvarchar] NULL,
	[Exception] [nvarchar] NULL,
	[ExceptionCount] [int] NOT NULL DEFAULT 0,
	[Retry] [bit] NOT NULL,
	[IsCanceled] [bit] NOT NULL DEFAULT 0,
	[Anomaly] [tinyint] NULL,
	[HasWarnings] [bit] NOT NULL DEFAULT 0
	);

CREATE TABLE [JobProperties](
	[JobId] [varchar](20) NOT NULL,
	[Properties] [nvarchar] NULL,
    PRIMARY KEY ([JobId])
 );

CREATE TABLE [MonitorActions](
	[Id] [INTEGER] PRIMARY KEY AUTOINCREMENT,
	[Title] [nvarchar](50) NOT NULL,
	[EventId] [int] NOT NULL,
	[EventArgument] [varchar](50) NULL,
	[JobName] [varchar](50) NULL,
	[JobGroup] [varchar](50) NULL,
	[Active] [bit] NOT NULL DEFAULT 1
	);

CREATE TABLE MonitorActionsGroups (
    MonitorId INTEGER NOT NULL,
    GroupId   INTEGER NOT NULL,
    PRIMARY KEY (MonitorId, GroupId),
	FOREIGN KEY(GroupId) REFERENCES Groups(Id),
	FOREIGN KEY(MonitorId) REFERENCES MonitorActions(Id)
);

CREATE TABLE MonitorActionsHooks (
    MonitorId INTEGER NOT NULL,
    Hook [varchar](50) NOT NULL,
    PRIMARY KEY (MonitorId, Hook),
	FOREIGN KEY(MonitorId) REFERENCES MonitorActions(Id)
);

CREATE TABLE [MonitorAlerts](
	[Id] [INTEGER] PRIMARY KEY AUTOINCREMENT,
	[MonitorId] [int] NOT NULL,
	[MonitorTitle] [nvarchar](50) NOT NULL,
	[EventId] [int] NOT NULL,
	[EventTitle] [varchar](100) NULL,
	[EventArgument] [varchar](50) NULL,
	[JobName] [varchar](50) NULL,
	[JobGroup] [varchar](50) NULL,
	[JobId] [varchar](20) NULL,
	[GroupId] [int] NOT NULL,
	[GroupName] [nvarchar](50) NOT NULL,
	[UsersCount] [int] NOT NULL,
	[Hook] [varchar](50) NOT NULL,
	[LogInstanceId] [varchar](250) NULL,
	[HasError] [bit] NOT NULL,
	[AlertDate] [datetime] NOT NULL,
	[Exception] [nvarchar] NULL,
	[AlertPayload] [nvarchar] NULL
	);

CREATE TABLE [MonitorCounters](
	[Id] [INTEGER] PRIMARY KEY AUTOINCREMENT,
	[MonitorId] [int] NOT NULL,
	[JobId] [varchar](20) NOT NULL,
	[Counter] [int] NOT NULL,
	[LastUpdate] [datetime] NULL
	);

CREATE TABLE [MonitorHooks](
	[Id] [INTEGER] PRIMARY KEY AUTOINCREMENT,
	[Name] [nvarchar](50) NOT NULL,
	[Description] [nvarchar](2000) NOT NULL,
	[Path] [nvarchar](1000) NOT NULL
	);

CREATE TABLE [MonitorMute](
	[Id] [INTEGER] PRIMARY KEY AUTOINCREMENT,
	[JobId] [varchar](20) NULL,
	[MonitorId] [int] NULL,
	[DueDate] [datetime] NULL
	);

CREATE TABLE [SecurityAudits](
	[Id] [INTEGER] PRIMARY KEY AUTOINCREMENT,
	[Title] [nvarchar](500) NOT NULL,
	[Username] [varchar](50) NOT NULL,
	[UserTitle] [nvarchar](101) NOT NULL,
	[DateCreated] [datetime] NOT NULL,
	[IsWarning] [bit] NOT NULL
	);

CREATE TABLE [Trace](
	[Id] [INTEGER] PRIMARY KEY AUTOINCREMENT,
	[Message] [nvarchar] NULL,
	[Level] [nvarchar](128) NULL,
	[TimeStamp] [datetimeoffset](7) NOT NULL,
	[Exception] [nvarchar] NULL,
	[LogEvent] [nvarchar] NULL
	);

CREATE TABLE [Users](
	[Id] [INTEGER] PRIMARY KEY AUTOINCREMENT,
	[Username] [varchar](50) NOT NULL,
	[Password] [varbinary](128) NOT NULL,
	[Salt] [varbinary](128) NOT NULL,
	[RoleId] [int] NOT NULL,
	[FirstName] [nvarchar](50) NOT NULL,
	[LastName] [nvarchar](50) NULL,
	[EmailAddress1] [nvarchar](250) NULL,
	[EmailAddress2] [nvarchar](250) NULL,
	[EmailAddress3] [nvarchar](250) NULL,
	[PhoneNumber1] [nvarchar](50) NULL,
	[PhoneNumber2] [nvarchar](50) NULL,
	[PhoneNumber3] [nvarchar](50) NULL,
	[AdditionalField1] [nvarchar](500) NULL,
	[AdditionalField2] [nvarchar](500) NULL,
	[AdditionalField3] [nvarchar](500) NULL,
	[AdditionalField4] [nvarchar](500) NULL,
	[AdditionalField5] [nvarchar](500) NULL,
    CONSTRAINT [IX_Users] UNIQUE ([Username] ASC)
	);

CREATE TABLE [UsersToGroups](
	[UserId] [int] NOT NULL,
	[GroupId] [int] NOT NULL,
    FOREIGN KEY(UserId) REFERENCES Users(Id),
    FOREIGN KEY(GroupId) REFERENCES Groups(Id),
	PRIMARY KEY ([UserId],[GroupId])
	);

CREATE TABLE [ConcurrentExecution](
	[Id] [INTEGER] PRIMARY KEY AUTOINCREMENT,
	[RecordDate] [datetime] NOT NULL,
	[Server] [nvarchar](100) NOT NULL,
	[InstanceId] [nvarchar](100) NOT NULL,
	[MaxConcurrent] [int] NOT NULL
	);

CREATE TABLE [ConcurrentQueue](
	[Id] [INTEGER] PRIMARY KEY AUTOINCREMENT,
	[RecordDate] [datetime] NOT NULL,
	[Server] [nvarchar](100) NOT NULL,
	[InstanceId] [nvarchar](100) NOT NULL,
	[ConcurrentValue] [int] NOT NULL
	);

CREATE TABLE [JobCounters](
	[Id] [INTEGER] PRIMARY KEY AUTOINCREMENT,
	[JobId] [varchar](20) NOT NULL,
	[RunDate] [date] NOT NULL,
	[TotalRuns] [int] NOT NULL,
	[SuccessRetries] [int] NULL,
	[FailRetries] [int] NULL,
	[Recovers] [int] NULL
	);

CREATE TABLE [JobDurationStatistics](
	[JobId] [varchar](20) NOT NULL,
	[AvgDuration] [numeric](18, 4) NOT NULL,
	[StdevDuration] [numeric](18, 4) NOT NULL,
	[Rows] [int] NOT NULL,
    PRIMARY KEY ([JobId])
	);

CREATE TABLE [JobEffectedRowsStatistics](
	[JobId] [varchar](20) NOT NULL,
	[AvgEffectedRows] [numeric](18, 4) NOT NULL,
	[StdevEffectedRows] [numeric](18, 4) NOT NULL,
	[Rows] [int] NOT NULL,
    PRIMARY KEY ([JobId])
 );

CREATE UNIQUE INDEX [IX_Groups] ON [Groups]
(
	[Name] ASC
);

CREATE INDEX [IX_JobInstanceLog] ON [JobInstanceLog]
(
	[HasWarnings] ASC
);

CREATE INDEX [IX_JobInstanceLog_InstanceId] ON [JobInstanceLog]
(
	[InstanceId] ASC,
	[StartDate] ASC
);

CREATE INDEX [IX_JobInstanceLog_JobGroup] ON [JobInstanceLog]
(
	[JobGroup] ASC,
	[StartDate] ASC
);

CREATE INDEX [IX_JobInstanceLog_JobId] ON [JobInstanceLog]
(
	[JobId] ASC,
	[StartDate] ASC
);

CREATE INDEX [IX_JobInstanceLog_JobType] ON [JobInstanceLog]
(
	[JobType] ASC,
	[StartDate] ASC
);

CREATE INDEX [IX_JobInstanceLog_StartDate] ON [JobInstanceLog]
(
	[StartDate] ASC
);

CREATE INDEX [IX_JobInstanceLog_StartGroup] ON [JobInstanceLog]
(
	[StartDate] ASC,
	[JobGroup] ASC
);

CREATE INDEX [IX_JobInstanceLog_StartGroupType] ON [JobInstanceLog]
(
	[StartDate] ASC,
	[JobGroup] ASC,
	[JobType] ASC
);

CREATE INDEX [IX_JobInstanceLog_StartType] ON [JobInstanceLog]
(
	[StartDate] ASC,
	[JobType] ASC
);

CREATE INDEX [IX_JobInstanceLog_Status] ON [JobInstanceLog]
(
	[Status] ASC,
	[StartDate] ASC
);

CREATE UNIQUE INDEX [IX_MonitorCounters] ON [MonitorCounters]
(
	[JobId] ASC,
	[MonitorId] ASC
);

CREATE UNIQUE INDEX [IX_MonitorHooks] ON [MonitorHooks]
(
	[Name] ASC
);

CREATE UNIQUE INDEX [IX_MonitorMute] ON [MonitorMute]
(
	[JobId] ASC,
	[MonitorId] ASC
);

CREATE UNIQUE INDEX [IX_JobCounters] ON [JobCounters]
(
	[RunDate] ASC,
	[JobId] ASC
);
