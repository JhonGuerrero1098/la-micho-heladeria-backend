using System.ComponentModel.DataAnnotations;

namespace FerreteriaAPI.Models
{
    // DTO para recibir los datos limpios desde Swagger sin errores de navegación
    public class UsuarioRegistroDto
    {
        public string NombreCompleto { get; set; } = null!;
        public string Email { get; set; } = null!;
        // Contraseña en texto plano; se guarda hasheada en Usuarios.ContrasenaHash
        public string Contrasena { get; set; } = null!;
        public int IdRol { get; set; }
    }

    public class UsuarioLoginDto
    {
        public string Email { get; set; } = null!;
        public string Contrasena { get; set; } = null!;
    }

    // PUT api/Usuarios/cambiar-password. Correo o IdUsuario identifican la cuenta (al menos uno);
    // deben corresponder al usuario del token.
    public class CambiarPasswordDto : IValidatableObject
    {
        [EmailAddress(ErrorMessage = "El correo no tiene un formato válido.")]
        public string? Correo { get; set; }

        public int? IdUsuario { get; set; }

        [Required(ErrorMessage = "La contraseña actual es obligatoria.")]
        public string PasswordActual { get; set; } = null!;

        [Required(ErrorMessage = "La nueva contraseña es obligatoria.")]
        [MinLength(6, ErrorMessage = "La nueva contraseña debe tener al menos 6 caracteres.")]
        public string NuevaPassword { get; set; } = null!;

        public IEnumerable<ValidationResult> Validate(ValidationContext validationContext)
        {
            if (string.IsNullOrWhiteSpace(Correo) && IdUsuario is null)
            {
                yield return new ValidationResult("Debe enviar el Correo o el IdUsuario.", new[] { nameof(Correo), nameof(IdUsuario) });
            }
        }
    }
}
