-- OI-329 T7: a throwaway LocalDB database for the login-shaped requests; dropped after the measurement.
CREATE DATABASE [oi329_t7];
GO
USE [oi329_t7];
CREATE TABLE dbo.Accounts (
    Id INT IDENTITY PRIMARY KEY,
    NormalizedEmail NVARCHAR(256) NOT NULL UNIQUE,
    PasswordHash NVARCHAR(512) NOT NULL,
    FailedAttempts INT NOT NULL);
CREATE TABLE dbo.Attempts (
    Id BIGINT IDENTITY PRIMARY KEY,
    Email NVARCHAR(256) NOT NULL,
    Source NVARCHAR(64) NOT NULL,
    At DATETIME2 NOT NULL,
    Succeeded BIT NOT NULL,
    INDEX IX_Attempts_Source_At (Source, At));
GO
