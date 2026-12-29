# The image of the simulated device. It has the files that "dotnet publish" wrote into the folder build.
FROM mcr.microsoft.com/dotnet/aspnet:10.0-resolute@sha256:71f8a18b46c3ef17d1b9b5eb1dcaa99a81c67e3f3c9a450e617d7e2781127a27
COPY build /opt/acme
ENTRYPOINT ["dotnet", "/opt/acme/Acme.Device.dll"]
