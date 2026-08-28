/*
  TongXinDu 初始化脚本
  用法：在 SSMS 中连接到目标实例后整份执行。
  注意：本脚本默认【不删除】已有表，避免误清生产数据。
*/

IF DB_ID(N'TongXinDu') IS NULL
BEGIN
    CREATE DATABASE [TongXinDu];
END
GO

USE [TongXinDu];
GO

IF OBJECT_ID(N'dbo.ShapingRecord', N'U') IS NULL
BEGIN
    CREATE TABLE dbo.ShapingRecord
    (
        Id               BIGINT IDENTITY(1,1) NOT NULL CONSTRAINT PK_ShapingRecord PRIMARY KEY,
        SN               NVARCHAR(80)  NOT NULL,
        MeasureIndex     INT           NOT NULL,
        CorrectionCount  INT           NOT NULL,
        CorrectionValue  INT           NOT NULL,
        CorrectionRatio  DECIMAL(10,4) NOT NULL,
        Torque           INT           NOT NULL,
        MaxEccentricPos  INT           NOT NULL,
        MaxEccentricVal  DECIMAL(10,4) NOT NULL,
        /* 偏心拟合坐标；已有库请另执行 ShapingRecord_AddEccentricXY.sql */
        EccentricX       DECIMAL(18,8) NULL,
        EccentricY       DECIMAL(18,8) NULL,
        CollectTime      DATETIME2(3)  NOT NULL CONSTRAINT DF_ShapingRecord_CollectTime DEFAULT (SYSDATETIME()),
        CreatedAt        DATETIME2(3)  NOT NULL CONSTRAINT DF_ShapingRecord_CreatedAt DEFAULT (SYSUTCDATETIME())
    );
END
GO

IF OBJECT_ID(N'dbo.ShapingPoint', N'U') IS NULL
BEGIN
    CREATE TABLE dbo.ShapingPoint
    (
        Id          BIGINT IDENTITY(1,1) NOT NULL CONSTRAINT PK_ShapingPoint PRIMARY KEY,
        RecordId    BIGINT         NOT NULL,
        PointIndex  TINYINT        NOT NULL,
        PointValue  DECIMAL(10,4)  NOT NULL,
        CONSTRAINT FK_ShapingPoint_Record
            FOREIGN KEY (RecordId) REFERENCES dbo.ShapingRecord(Id),
        CONSTRAINT CK_ShapingPoint_PointIndex
            CHECK (PointIndex BETWEEN 1 AND 12),
        CONSTRAINT UQ_ShapingPoint_Record_Point
            UNIQUE (RecordId, PointIndex)
    );
END
GO

IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = N'IX_ShapingRecord_SN_CollectTime' AND object_id = OBJECT_ID(N'dbo.ShapingRecord'))
BEGIN
    CREATE NONCLUSTERED INDEX IX_ShapingRecord_SN_CollectTime
        ON dbo.ShapingRecord (SN ASC, CollectTime DESC)
        INCLUDE (MeasureIndex, CorrectionCount, MaxEccentricPos, MaxEccentricVal);
END
GO

IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = N'IX_ShapingRecord_CollectTime' AND object_id = OBJECT_ID(N'dbo.ShapingRecord'))
BEGIN
    CREATE NONCLUSTERED INDEX IX_ShapingRecord_CollectTime
        ON dbo.ShapingRecord (CollectTime ASC)
        INCLUDE (SN, CorrectionCount, MaxEccentricPos);
END
GO

IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = N'IX_ShapingPoint_RecordId_PointIndex' AND object_id = OBJECT_ID(N'dbo.ShapingPoint'))
BEGIN
    CREATE NONCLUSTERED INDEX IX_ShapingPoint_RecordId_PointIndex
        ON dbo.ShapingPoint (RecordId ASC, PointIndex ASC)
        INCLUDE (PointValue);
END
GO
