-- Additive update for Cluster G (Matchmaking & Elo: G01-G04).
-- Safe to run multiple times on an existing database.
SET ANSI_NULLS ON;
SET QUOTED_IDENTIFIER ON;
GO

-- G02: Concurrency token for Phong_Ghep_Tran
IF COL_LENGTH(N'dbo.Phong_Ghep_Tran', N'row_version') IS NULL
    ALTER TABLE dbo.Phong_Ghep_Tran ADD row_version rowversion NOT NULL;
GO
