/*
  新建 dbo.ShapingPushEvent：一次推动效果（Before → After）
  唯一键 AfterRecordId；时序配对用 CollectTime/Id，不用 CorrectionCount。
  已有库请在 TongXinDu 中整份执行；程序不自动跑 DDL。
  注意：不修改 TongXinDu_Init.sql。
*/

USE [TongXinDu];
GO

IF OBJECT_ID(N'dbo.ShapingPushEvent', N'U') IS NULL
BEGIN
    CREATE TABLE dbo.ShapingPushEvent
    (
        Id                         BIGINT IDENTITY(1,1) NOT NULL
            CONSTRAINT PK_ShapingPushEvent PRIMARY KEY,
        SN                         NVARCHAR(80)  NOT NULL,
        BeforeRecordId             BIGINT        NOT NULL,
        AfterRecordId              BIGINT        NOT NULL,
        PushPoint                  TINYINT       NOT NULL,
        PushPairIndex              TINYINT       NOT NULL,
        DfBefore                   DECIMAL(18,8) NOT NULL,
        DfAfter                    DECIMAL(18,8) NOT NULL,
        DfImprovement              DECIMAL(18,8) NOT NULL,
        PushRatePct                DECIMAL(8,2)  NULL,
        DeltaX                     DECIMAL(18,8) NULL,
        DeltaY                     DECIMAL(18,8) NULL,
        MoveResponse               DECIMAL(18,8) NULL,
        SamePointPushCount         INT           NOT NULL,
        IsRepeatPush               BIT           NOT NULL,
        RepeatPushLevel            TINYINT       NOT NULL,
        LowResponseFlag            BIT           NOT NULL,
        OvershootFlag              BIT           NOT NULL,
        IsDuplicateCorrectionCount BIT           NOT NULL
            CONSTRAINT DF_ShapingPushEvent_IsDupCC DEFAULT (0),
        RuleVersion                INT           NOT NULL,
        ComputedAt                 DATETIME2(3)  NOT NULL
            CONSTRAINT DF_ShapingPushEvent_ComputedAt DEFAULT (SYSUTCDATETIME()),
        CONSTRAINT FK_ShapingPushEvent_Before
            FOREIGN KEY (BeforeRecordId) REFERENCES dbo.ShapingRecord(Id),
        CONSTRAINT FK_ShapingPushEvent_After
            FOREIGN KEY (AfterRecordId) REFERENCES dbo.ShapingRecord(Id),
        CONSTRAINT UQ_ShapingPushEvent_AfterRecordId
            UNIQUE (AfterRecordId)
    );
END
GO

IF NOT EXISTS (
    SELECT 1 FROM sys.indexes
    WHERE name = N'IX_ShapingPushEvent_SN' AND object_id = OBJECT_ID(N'dbo.ShapingPushEvent'))
BEGIN
    CREATE NONCLUSTERED INDEX IX_ShapingPushEvent_SN
        ON dbo.ShapingPushEvent (SN ASC, AfterRecordId ASC)
        INCLUDE (PushPoint, PushRatePct, LowResponseFlag, OvershootFlag);
END
GO

IF NOT EXISTS (
    SELECT 1 FROM sys.indexes
    WHERE name = N'IX_ShapingPushEvent_PushPoint' AND object_id = OBJECT_ID(N'dbo.ShapingPushEvent'))
BEGIN
    CREATE NONCLUSTERED INDEX IX_ShapingPushEvent_PushPoint
        ON dbo.ShapingPushEvent (PushPoint ASC)
        INCLUDE (LowResponseFlag, OvershootFlag, PushRatePct, DfBefore);
END
GO

IF NOT EXISTS (
    SELECT 1 FROM sys.indexes
    WHERE name = N'IX_ShapingPushEvent_LowResp' AND object_id = OBJECT_ID(N'dbo.ShapingPushEvent'))
BEGIN
    CREATE NONCLUSTERED INDEX IX_ShapingPushEvent_LowResp
        ON dbo.ShapingPushEvent (LowResponseFlag ASC, SN ASC)
        WHERE LowResponseFlag = 1;
END
GO
