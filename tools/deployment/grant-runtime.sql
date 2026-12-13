IF DB_NAME() <> N'NebimLabCompose'
    THROW 51000, 'Unexpected sandbox database.', 1;

IF OBJECT_ID(N'dbo.OrderOutboxMessages', N'U') IS NULL
    OR OBJECT_ID(N'dbo.ProcessedOrderReservations', N'U') IS NULL
    THROW 51001, 'The migration bundle did not create the messaging tables.', 1;

IF SUSER_ID(N'nebimlab_runtime') IS NULL
    CREATE LOGIN [nebimlab_runtime] WITH PASSWORD = '$(NebimLabRuntimePassword)';

IF USER_ID(N'nebimlab_runtime') IS NULL
    CREATE USER [nebimlab_runtime] FOR LOGIN [nebimlab_runtime];

IF IS_ROLEMEMBER(N'db_datareader', N'nebimlab_runtime') = 0
    ALTER ROLE [db_datareader] ADD MEMBER [nebimlab_runtime];

IF IS_ROLEMEMBER(N'db_datawriter', N'nebimlab_runtime') = 0
    ALTER ROLE [db_datawriter] ADD MEMBER [nebimlab_runtime];
