FROM mcr.microsoft.com/dotnet/aspnet:10.0
ARG PROJECT
WORKDIR /app
COPY publish/${PROJECT}/ ./
RUN mkdir -p .keys uploads && chown app:app .keys uploads && chmod 700 .keys
USER app
EXPOSE 8080
CMD ["dotnet","Slottergeist.Web.dll"]
