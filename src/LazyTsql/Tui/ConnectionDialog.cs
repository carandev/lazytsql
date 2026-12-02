using LazyTsql.Core;
using LazyTsql.Core.Connections;
using LazyTsql.Postgres;
using LazyTsql.SqlServer;
using Terminal.Gui.App;
using Terminal.Gui.Drawing;
using Terminal.Gui.ViewBase;
using Terminal.Gui.Views;

namespace LazyTsql.Tui;

/// <summary>
/// Add or edit a saved connection, either as a raw connection string or as individual login fields, for SQL Server or
/// PostgreSQL. Profiles always store a connection string and the engine it belongs to; the fields mode builds and
/// parses it with that engine's own form.
/// </summary>
public static class ConnectionDialog
{
    private const int LabelWidth = 20;
    private const int StringMode = 0;
    private const int FieldsMode = 1;
    private const int SqlServerProvider = 0;
    private const int PostgresProvider = 1;

    private static readonly string[] SslModes = ["Disable", "Allow", "Prefer", "Require", "Verify CA", "Verify Full"];

    public static ConnectionProfile? Show(IApplication app, ConnectionProfile? existing)
    {
        ConnectionProfile? result = null;
        var sqlParsed = existing is { Provider: DatabaseProvider.SqlServer } ? SqlServerConnectionFields.TryParse(existing.ConnectionString) : null;
        var postgresParsed = existing is { Provider: DatabaseProvider.Postgres }
            ? PostgresConnectionFields.TryParse(existing.ConnectionString)
            : null;

        var dialog = new Dialog
        {
            Title = existing is null ? "New connection" : $"Edit {existing.Name}",
            Width = Dim.Percent(80),
            Height = 22,
            BorderStyle = LineStyle.Rounded,
            Data = KeyContext.ConnectionForm,
            HotKeySpecifier = Theme.NoHotKey,
        };

        var name = Field(dialog, "Name", 1, existing?.Name);
        var provider = new OptionSelector
        {
            X = LabelWidth,
            Y = 2,
            Orientation = Orientation.Horizontal,
            // One Tab stop per selector; arrow keys pick the option.
            TabBehavior = TabBehavior.NoStop,
            Labels = ["SQL Server", "PostgreSQL"],
            Value = existing is { Provider: DatabaseProvider.Postgres } ? PostgresProvider : SqlServerProvider,
        };
        dialog.Add(new Label { Text = "Provider:", X = 1, Y = 2 }, provider);

        var mode = new OptionSelector
        {
            X = LabelWidth,
            Y = 3,
            Orientation = Orientation.Horizontal,
            TabBehavior = TabBehavior.NoStop,
            Labels = ["Connection string", "Fields"],
            Value = existing is null || sqlParsed is not null || postgresParsed is not null ? FieldsMode : StringMode,
        };
        dialog.Add(new Label { Text = "Mode:", X = 1, Y = 3 }, mode);

        var stringPane = new View { X = 0, Y = 5, Width = Dim.Fill(), Height = 9, CanFocus = true };
        var connection = Field(stringPane, "Connection string", 0, existing?.ConnectionString);
        stringPane.Add(new Label
        {
            Text = "SQL Server: Server=localhost,1433;Database=app;User Id=sa;Password=${DB_PASSWORD};TrustServerCertificate=true",
            X = 1,
            Y = 2,
            HotKeySpecifier = Theme.NoHotKey,
        });
        stringPane.Add(new Label
        {
            Text = "PostgreSQL: Host=localhost;Port=5432;Database=app;Username=app;Password=${DB_PASSWORD};SSL Mode=Prefer",
            X = 1,
            Y = 3,
            HotKeySpecifier = Theme.NoHotKey,
        });

        var sqlFieldsPane = new View { X = 0, Y = 5, Width = Dim.Fill(), Height = 9, CanFocus = true };
        var server = Field(sqlFieldsPane, "Server", 0, sqlParsed?.Server ?? "localhost", width: Dim.Percent(50));
        var port = new TextField { Text = sqlParsed?.Port ?? string.Empty, X = Pos.Right(server) + 8, Y = 0, Width = 8 };
        sqlFieldsPane.Add(new Label { Text = "Port:", X = Pos.Right(server) + 2, Y = 0 }, port);
        var database = Field(sqlFieldsPane, "Database", 1, sqlParsed?.Database, width: Dim.Fill(17));
        sqlFieldsPane.Add(new Label { Text = "(empty = all)", X = Pos.AnchorEnd(15), Y = 1 });
        var authentication = new OptionSelector
        {
            X = LabelWidth,
            Y = 2,
            Orientation = Orientation.Horizontal,
            TabBehavior = TabBehavior.NoStop,
            Labels = ["SQL Server login", "Integrated (Windows/Kerberos)"],
            Value = sqlParsed?.Authentication == SqlServerAuthentication.Integrated ? 1 : 0,
        };
        sqlFieldsPane.Add(new Label { Text = "Authentication:", X = 1, Y = 2 }, authentication);
        var user = Field(sqlFieldsPane, "User", 3, sqlParsed?.User);
        var password = Field(sqlFieldsPane, "Password", 4, sqlParsed?.Password);
        password.Secret = true;
        var encrypt = new CheckBox { Text = "Encrypt", X = LabelWidth, Y = 5, Value = sqlParsed is null || sqlParsed.Encrypt ? CheckState.Checked : CheckState.UnChecked };
        var trust = new CheckBox
        {
            Text = "Trust server certificate",
            X = Pos.Right(encrypt) + 3,
            Y = 5,
            Value = (sqlParsed?.TrustServerCertificate ?? true) ? CheckState.Checked : CheckState.UnChecked,
        };
        sqlFieldsPane.Add(encrypt, trust);
        sqlFieldsPane.Add(new Label { Text = "Tip: type ${VAR} as the password to read it from an environment variable.", X = 1, Y = 7 });

        var postgresFieldsPane = new View { X = 0, Y = 5, Width = Dim.Fill(), Height = 9, CanFocus = true };
        var host = Field(postgresFieldsPane, "Host", 0, postgresParsed?.Host ?? "localhost", width: Dim.Percent(50));
        var postgresPort = new TextField
        {
            Text = (postgresParsed?.Port ?? 5432).ToString(System.Globalization.CultureInfo.InvariantCulture),
            X = Pos.Right(host) + 8,
            Y = 0,
            Width = 8,
        };
        postgresFieldsPane.Add(new Label { Text = "Port:", X = Pos.Right(host) + 2, Y = 0 }, postgresPort);
        var postgresDatabase = Field(postgresFieldsPane, "Database", 1, postgresParsed?.Database, width: Dim.Fill(17));
        postgresFieldsPane.Add(new Label { Text = "(empty = all)", X = Pos.AnchorEnd(15), Y = 1 });
        var postgresUser = Field(postgresFieldsPane, "User", 2, postgresParsed?.User);
        var postgresPassword = Field(postgresFieldsPane, "Password", 3, postgresParsed?.Password);
        postgresPassword.Secret = true;
        var sslMode = new OptionSelector
        {
            X = LabelWidth,
            Y = 4,
            Orientation = Orientation.Horizontal,
            TabBehavior = TabBehavior.NoStop,
            Labels = SslModes,
            Value = (int)(postgresParsed?.SslMode ?? PostgresSslMode.Prefer),
        };
        postgresFieldsPane.Add(new Label { Text = "SSL Mode:", X = 1, Y = 4 }, sslMode);
        postgresFieldsPane.Add(new Label { Text = "Tip: type ${VAR} as the password to read it from an environment variable.", X = 1, Y = 6 });

        var production = new CheckBox
        {
            Text = "Production (warn before running queries that modify data)",
            X = 1,
            Y = 15,
            Value = existing?.IsProduction ?? false ? CheckState.Checked : CheckState.UnChecked,
        };
        var error = new Label { Text = string.Empty, X = 1, Y = 16, HotKeySpecifier = Theme.NoHotKey };
        dialog.Add(stringPane, sqlFieldsPane, postgresFieldsPane, production, error);

        var isPostgres = () => provider.Value == PostgresProvider;

        SqlServerConnectionFields ReadSqlFields() => new(
            server.Text,
            port.Text,
            database.Text,
            authentication.Value == 1 ? SqlServerAuthentication.Integrated : SqlServerAuthentication.SqlLogin,
            user.Text,
            password.Text,
            trust.Value == CheckState.Checked,
            encrypt.Value == CheckState.Checked);

        // Null when the port is not a number the driver accepts, which Save reports.
        PostgresConnectionFields? ReadPostgresFields() =>
            int.TryParse(postgresPort.Text.Trim(), out var number) && number is > 0 and <= 65535
                ? new PostgresConnectionFields(
                    host.Text,
                    postgresDatabase.Text,
                    postgresUser.Text,
                    postgresPassword.Text,
                    number,
                    (PostgresSslMode)sslMode.Value)
                : null;

        void ApplyMode()
        {
            var fields = mode.Value == FieldsMode;
            stringPane.Visible = !fields;
            sqlFieldsPane.Visible = fields && !isPostgres();
            postgresFieldsPane.Visible = fields && isPostgres();
            user.Enabled = password.Enabled = authentication.Value != 1;
        }

        // Fills the visible fields from the typed connection string, in the provider's own form.
        void ParseIntoFields()
        {
            if (isPostgres())
            {
                if (PostgresConnectionFields.TryParse(connection.Text) is not { } fields)
                {
                    error.Text = "This connection string has settings the form cannot show; keep editing it as text.";
                    mode.Value = StringMode;
                    return;
                }

                host.Text = fields.Host;
                postgresPort.Text = fields.Port.ToString(System.Globalization.CultureInfo.InvariantCulture);
                postgresDatabase.Text = fields.Database;
                postgresUser.Text = fields.User;
                postgresPassword.Text = fields.Password;
                sslMode.Value = (int)fields.SslMode;
                return;
            }

            if (SqlServerConnectionFields.TryParse(connection.Text) is not { } sql)
            {
                error.Text = "This connection string has settings the form cannot show; keep editing it as text.";
                mode.Value = StringMode;
                return;
            }

            server.Text = sql.Server;
            port.Text = sql.Port;
            database.Text = sql.Database;
            authentication.Value = sql.Authentication == SqlServerAuthentication.Integrated ? 1 : 0;
            user.Text = sql.User;
            password.Text = sql.Password;
            encrypt.Value = sql.Encrypt ? CheckState.Checked : CheckState.UnChecked;
            trust.Value = sql.TrustServerCertificate ? CheckState.Checked : CheckState.UnChecked;
        }

        mode.ValueChanged += (_, _) =>
        {
            error.Text = string.Empty;
            if (mode.Value == StringMode)
            {
                // Switching away from fields keeps what was typed there in the connection string.
                var built = isPostgres()
                    ? ReadPostgresFields()?.ToConnectionString()
                    : string.IsNullOrWhiteSpace(server.Text) ? null : ReadSqlFields().ToConnectionString();
                if (built is not null) connection.Text = built;
            }
            else if (!string.IsNullOrWhiteSpace(connection.Text))
            {
                ParseIntoFields();
            }

            ApplyMode();
        };
        provider.ValueChanged += (_, _) =>
        {
            error.Text = string.Empty;
            // The typed string stays as it is; the fields of the chosen engine show, parsed from it when they can.
            if (mode.Value == FieldsMode && !string.IsNullOrWhiteSpace(connection.Text)) ParseIntoFields();
            ApplyMode();
        };
        authentication.ValueChanged += (_, _) => ApplyMode();
        ApplyMode();

        var save = new Button { Text = "Save", IsDefault = true };
        var cancel = new Button { Text = "Cancel" };
        save.Accepting += (_, e) =>
        {
            e.Handled = true;
            var trimmedName = name.Text.Trim();
            var connectionString = mode.Value == FieldsMode
                ? isPostgres() ? ReadPostgresFields()?.ToConnectionString() : string.IsNullOrWhiteSpace(server.Text) ? null : ReadSqlFields().ToConnectionString()
                : connection.Text.Trim();
            if (trimmedName.Length == 0 || string.IsNullOrEmpty(connectionString))
            {
                error.Text = mode.Value == FieldsMode
                    ? isPostgres() ? "Name and host are required, and the port must be a number." : "Name and server are required."
                    : "Name and connection string are required.";
                return;
            }

            result = new ConnectionProfile(
                trimmedName,
                connectionString,
                production.Value == CheckState.Checked,
                isPostgres() ? DatabaseProvider.Postgres : DatabaseProvider.SqlServer);
            app.RequestStop(dialog);
        };
        cancel.Accepting += (_, e) =>
        {
            e.Handled = true;
            app.RequestStop(dialog);
        };

        dialog.AddButton(cancel);
        dialog.AddButton(save);
        Theme.StyleDialog(dialog);
        Theme.StyleButtons(cancel, save);
        KeySequenceGuard.Run(app, dialog);
        dialog.Dispose();
        return result;
    }

    private static TextField Field(View container, string label, int y, string? value, Dim? width = null)
    {
        var field = new TextField { Text = value ?? string.Empty, X = LabelWidth, Y = y, Width = width ?? Dim.Fill(2) };
        container.Add(new Label { Text = $"{label}:", X = 1, Y = y }, field);
        return field;
    }
}
