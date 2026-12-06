using ChurchAttendance.SharedKernel.Results;

namespace ChurchAttendance.Application.CheckIn;

// The expected ways a Sainte Cène correction can fail. Messages are shown to the user as is.
public static class SainteCeneErrors
{
    public static readonly Error MemberNotFound = new("sainte_cene.member_not_found",
        "Ce membre n'existe plus. Rechargez la page.");
    public static readonly Error MemberNotEligible = new("sainte_cene.member_not_eligible",
        "Seul un membre actif et baptisé peut recevoir la Sainte Cène.");
    public static readonly Error NotASunday = new("sainte_cene.not_a_sunday",
        "La Sainte Cène se corrige un dimanche : choisissez un dimanche.");
    public static readonly Error InTheFuture = new("sainte_cene.in_the_future",
        "Ce dimanche n'est pas encore passé : rien à corriger.");
    public static readonly Error AlreadyRecorded = new("sainte_cene.already_recorded",
        "Cette Sainte Cène est déjà enregistrée.");
    public static readonly Error NotRecorded = new("sainte_cene.not_recorded",
        "Aucune Sainte Cène n'est enregistrée pour ce membre ce dimanche-là. Rechargez la page.");
}
