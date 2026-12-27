FROM mcr.microsoft.com/dotnet/sdk:10.0 AS build
ARG PROJECT=Web
WORKDIR /work
COPY Directory.Build.props NuGet.Config ./
COPY src/ src/
RUN dotnet publish src/Slottergeist.${PROJECT}/Slottergeist.${PROJECT}.csproj -c Release -o /publish -p:UseAppHost=false

FROM mcr.microsoft.com/dotnet/aspnet:10.0
WORKDIR /app
COPY --from=build /publish/ ./
RUN mkdir -p .keys uploads && chown -R app:app .keys uploads && chmod 700 .keys
USER app
EXPOSE 8080 8443
CMD ["dotnet","Slottergeist.Web.dll"]
