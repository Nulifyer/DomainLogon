IF SUSER_ID(N'CORP\appuser') IS NULL CREATE LOGIN [CORP\appuser] FROM WINDOWS;
IF SUSER_ID(N'CORP\appgroup') IS NULL CREATE LOGIN [CORP\appgroup] FROM WINDOWS;
IF DB_ID(N'appdb') IS NULL CREATE DATABASE appdb;
GO
USE appdb;
IF OBJECT_ID(N'Orders') IS NULL CREATE TABLE Orders (id int IDENTITY PRIMARY KEY, customer nvarchar(100) NOT NULL, total decimal(18, 2) NOT NULL);
IF USER_ID(N'CORP\appuser') IS NULL
BEGIN
  CREATE USER [CORP\appuser] FOR LOGIN [CORP\appuser];
  ALTER ROLE db_datareader ADD MEMBER [CORP\appuser];
  ALTER ROLE db_datawriter ADD MEMBER [CORP\appuser];
END
