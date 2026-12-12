using Kemra.Api;

var command = AdminOwnerProvisioning.ParseCommand(args);

if (command.Mode == ProvisionCommandMode.Invalid)
{
    Console.Error.WriteLine(command.Error);
    return 2;
}

if (command.Mode == ProvisionCommandMode.Provision)
{
    return await AdminOwnerProvisioning.RunAsync(command);
}

if (command.Mode == ProvisionCommandMode.ProvisionProduction)
{
    return await AdminOwnerProvisioning.RunAsync(command);
}

await KemraApi.CreateApp(args).RunAsync();
return 0;
